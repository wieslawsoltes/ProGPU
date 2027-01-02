using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ProGPU.Transpiler.EffectGraph;

public enum CompiledInputSourceKind
{
    Content = 0,
    Backdrop = 1,
    ChildImage = 2,
    IntermediateSlot = 3,
    PlanarLuma = 4,
    PlanarChroma = 5
}

public sealed record CompiledPassInput(
    int BindingIndex,
    CompiledInputSourceKind SourceKind,
    int SlotIndex);

public sealed class CompiledEffectPass
{
    private readonly float[] _initialUniformData;

    public CompiledEffectPass(
        int passIndex,
        string label,
        string wgslSource,
        int uniformByteSize,
        float[] initialUniformData,
        IReadOnlyList<EffectUniformBinding> uniformBindings,
        EffectSamplerMode samplerMode,
        IReadOnlyList<CompiledPassInput> inputs,
        int outputSlot,
        int downsampleShift,
        int haloPixels,
        EffectPixelFormat targetFormat,
        IReadOnlyList<int> fusedNodeIds)
    {
        PassIndex = passIndex;
        Label = label;
        WgslSource = wgslSource;
        UniformByteSize = uniformByteSize;
        _initialUniformData = (float[])initialUniformData.Clone();
        UniformBindings = new ReadOnlyCollection<EffectUniformBinding>(new List<EffectUniformBinding>(uniformBindings));
        SamplerMode = samplerMode;
        Inputs = new ReadOnlyCollection<CompiledPassInput>(new List<CompiledPassInput>(inputs));
        OutputSlot = outputSlot;
        DownsampleShift = downsampleShift;
        HaloPixels = haloPixels;
        TargetFormat = targetFormat;
        FusedNodeIds = new ReadOnlyCollection<int>(new List<int>(fusedNodeIds));
    }

    public int PassIndex { get; }
    public string Label { get; }
    public string WgslSource { get; }
    public int UniformByteSize { get; }
    public ReadOnlySpan<float> InitialUniformData => _initialUniformData;
    public ReadOnlyCollection<EffectUniformBinding> UniformBindings { get; }
    public EffectSamplerMode SamplerMode { get; }
    public ReadOnlyCollection<CompiledPassInput> Inputs { get; }

    /// <summary>
    /// Pooled intermediate texture slot index, or <c>-1</c> when writing directly to the final render target.
    /// </summary>
    public int OutputSlot { get; }

    public int DownsampleShift { get; }
    public int HaloPixels { get; }
    public EffectPixelFormat TargetFormat { get; }
    public ReadOnlyCollection<int> FusedNodeIds { get; }

    public float[] CopyInitialUniformData() => (float[])_initialUniformData.Clone();
}

public sealed class CompiledEffectGraph
{
    public CompiledEffectGraph(
        string pipelineCacheKey,
        ulong structuralHash,
        IReadOnlyList<CompiledEffectPass> passes,
        int intermediateSlotCount,
        int totalHaloPixels,
        EffectPixelFormat outputFormat,
        IReadOnlyList<int> topologicalOrder)
    {
        PipelineCacheKey = pipelineCacheKey;
        StructuralHash = structuralHash;
        Passes = new ReadOnlyCollection<CompiledEffectPass>(new List<CompiledEffectPass>(passes));
        IntermediateSlotCount = intermediateSlotCount;
        TotalHaloPixels = totalHaloPixels;
        OutputFormat = outputFormat;
        TopologicalOrder = new ReadOnlyCollection<int>(new List<int>(topologicalOrder));
    }

    public string PipelineCacheKey { get; }
    public ulong StructuralHash { get; }
    public ReadOnlyCollection<CompiledEffectPass> Passes { get; }
    public int IntermediateSlotCount { get; }
    public int TotalHaloPixels { get; }
    public EffectPixelFormat OutputFormat { get; }
    public ReadOnlyCollection<int> TopologicalOrder { get; }

    /// <summary>
    /// Allocates mutable per-pass uniform float buffers initialized with the graph's default values.
    /// </summary>
    public float[][] CreateMutableUniformBuffers()
    {
        var buffers = new float[Passes.Count][];
        for (int i = 0; i < Passes.Count; i++)
        {
            buffers[i] = Passes[i].CopyInitialUniformData();
        }

        return buffers;
    }

    /// <summary>
    /// Updates dynamic uniform float values for a node without triggering pipeline recompilation.
    /// </summary>
    public bool TryUpdateNodeUniforms(
        float[][] passUniformBuffers,
        int nodeId,
        ReadOnlySpan<float> values,
        int floatOffsetWithinNode = 0)
    {
        ArgumentNullException.ThrowIfNull(passUniformBuffers);
        if (passUniformBuffers.Length != Passes.Count || floatOffsetWithinNode < 0 || values.IsEmpty)
        {
            return false;
        }

        for (int i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                return false;
            }
        }

        bool updated = false;
        for (int p = 0; p < Passes.Count; p++)
        {
            var pass = Passes[p];
            if (passUniformBuffers[p] is null)
            {
                return false;
            }

            for (int b = 0; b < pass.UniformBindings.Count; b++)
            {
                var binding = pass.UniformBindings[b];
                if (binding.NodeId != nodeId)
                {
                    continue;
                }

                int available = binding.FloatCount - floatOffsetWithinNode;
                if (available <= 0)
                {
                    continue;
                }

                int count = Math.Min(values.Length, available);
                int destOffset = binding.FloatOffset + floatOffsetWithinNode;
                if (destOffset < 0 || destOffset + count > passUniformBuffers[p].Length)
                {
                    return false;
                }

                for (int i = 0; i < count; i++)
                {
                    passUniformBuffers[p][destOffset + i] = values[i];
                }

                updated = true;
            }
        }

        return updated;
    }
}

public static class EffectGraphCompiler
{
    public static IReadOnlyList<EffectValidationError> Validate(EffectGraphDefinition? graph)
    {
        var errors = new List<EffectValidationError>();
        if (graph is null)
        {
            errors.Add(new EffectValidationError("GRAPH_NULL", null, "Effect graph definition cannot be null."));
            return errors;
        }

        if (graph.Nodes.Count == 0)
        {
            errors.Add(new EffectValidationError("GRAPH_EMPTY", null, "Effect graph must contain at least one node."));
            return errors;
        }

        if (graph.Nodes.Count > EffectGraphLimits.MaxNodes)
        {
            errors.Add(new EffectValidationError(
                "MAX_NODES_EXCEEDED",
                null,
                $"Effect graph contains {graph.Nodes.Count} nodes, exceeding maximum {EffectGraphLimits.MaxNodes}."));
        }

        var byId = new Dictionary<int, EffectNode>(graph.Nodes.Count);
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            if (!byId.TryAdd(node.Id, node))
            {
                errors.Add(new EffectValidationError("DUPLICATE_NODE_ID", node.Id, $"Duplicate node id {node.Id}."));
            }
        }

        if (!byId.ContainsKey(graph.OutputNodeId))
        {
            errors.Add(new EffectValidationError(
                "OUTPUT_NODE_NOT_FOUND",
                graph.OutputNodeId,
                $"Output node id {graph.OutputNodeId} does not exist in the graph."));
        }

        foreach (var node in graph.Nodes)
        {
            ValidateNode(node, byId, errors);
        }

        if (errors.Count == 0)
        {
            ValidateAcyclicAndDepth(graph, byId, errors);
        }

        return errors;
    }

    /// <summary>
    /// Computes the canonical structural pipeline cache key directly from an <see cref="EffectGraphDefinition"/>
    /// without emitting WGSL or running ShaderToy transpilation, allowing callers to perform O(V+E) cache lookups.
    /// </summary>
    public static string ComputeStructuralCacheKey(EffectGraphDefinition graph) =>
        ComputeStructuralKey(graph).PipelineCacheKey;

    /// <summary>
    /// Computes the canonical structural pipeline cache key and 64-bit structural hash directly from an
    /// <see cref="EffectGraphDefinition"/> without compiling pass shaders.
    /// </summary>
    public static (string PipelineCacheKey, ulong StructuralHash) ComputeStructuralKey(EffectGraphDefinition graph)
    {
        var errors = Validate(graph);
        if (errors.Count > 0)
        {
            throw new EffectGraphValidationException(errors);
        }

        var byId = new Dictionary<int, EffectNode>(graph.Nodes.Count);
        foreach (var node in graph.Nodes)
        {
            byId[node.Id] = node;
        }

        var reachable = new HashSet<int>();
        var topo = new List<int>();
        CollectTopo(graph.OutputNodeId, byId, reachable, topo);
        return ComputeStructuralKeyCore(graph, byId, topo);
    }

    /// <summary>
    /// Populates mutable per-pass uniform buffers from <paramref name="graph"/>'s current node parameter values
    /// without recompiling WGSL, ensuring structural cache hits reflect animated parameter changes.
    /// </summary>
    public static void PopulateUniformBuffers(
        EffectGraphDefinition graph,
        CompiledEffectGraph compiled,
        float[][] passUniformBuffers)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(compiled);
        ArgumentNullException.ThrowIfNull(passUniformBuffers);

        var byId = new Dictionary<int, EffectNode>(graph.Nodes.Count);
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            byId[node.Id] = node;
        }

        var temp = new float[40];
        for (int i = 0; i < compiled.TopologicalOrder.Count; i++)
        {
            int nodeId = compiled.TopologicalOrder[i];
            if (!byId.TryGetValue(nodeId, out EffectNode? n))
            {
                continue;
            }

            int count = PackNodeDynamicUniforms(n, byId, ref temp);
            if (count > 0)
            {
                compiled.TryUpdateNodeUniforms(passUniformBuffers, n.Id, temp.AsSpan(0, count));
            }
        }
    }

    private static int PackNodeDynamicUniforms(EffectNode n, Dictionary<int, EffectNode> byId, ref float[] buffer)
    {
        static void WriteVec4(float[] dst, int vecIndex, Vector4 v)
        {
            int o = vecIndex * 4;
            dst[o + 0] = v.X;
            dst[o + 1] = v.Y;
            dst[o + 2] = v.Z;
            dst[o + 3] = v.W;
        }

        var p = n.ParametersSpan;
        switch (n.Kind)
        {
            case EffectNodeKind.PlanarYuv:
                WriteVec4(buffer, 0, new Vector4((float)(int)n.YuvColorSpace, (float)(int)n.TransferFunction, n.YuvFullRange ? 1f : 0f, n.Flag0 ? 1f : 0f));
                WriteVec4(buffer, 1, new Vector4(n.PaperWhiteNits, n.HdrMaxNits, 1f, 0f));
                return 8;

            case EffectNodeKind.ColorSource:
                WriteVec4(buffer, 0, n.Color);
                return 4;

            case EffectNodeKind.ShaderToyGlsl:
                WriteVec4(buffer, 0, new Vector4(
                    p.Length > 0 ? p[0] : 0f,
                    p.Length > 1 ? p[1] : (1f / 60f),
                    p.Length > 2 ? p[2] : 0f,
                    p.Length > 3 ? p[3] : 60f));
                WriteVec4(buffer, 1, p.Length >= 8 ? new Vector4(p[4], p[5], p[6], p[7]) : Vector4.Zero);
                return 8;

            case EffectNodeKind.ColorMatrix:
                if (p.Length < 20) return 0;
                p[..20].CopyTo(buffer);
                return 20;

            case EffectNodeKind.Tint:
                WriteVec4(buffer, 0, n.Color);
                WriteVec4(buffer, 1, new Vector4(p.Length > 0 ? p[0] : 1f, 0f, 0f, 0f));
                return 8;

            case EffectNodeKind.Saturation:
            case EffectNodeKind.Sepia:
            case EffectNodeKind.Invert:
            case EffectNodeKind.Opacity:
            case EffectNodeKind.Blend:
                WriteVec4(buffer, 0, new Vector4(p.Length > 0 ? p[0] : 1f, 0f, 0f, 0f));
                return 4;

            case EffectNodeKind.BrightnessContrast:
                WriteVec4(buffer, 0, new Vector4(p.Length > 0 ? p[0] : 0f, p.Length > 1 ? p[1] : 1f, 0f, 0f));
                return 4;

            case EffectNodeKind.LinearTransfer:
            case EffectNodeKind.CustomWgslExpr:
                WriteVec4(buffer, 0, n.Color);
                WriteVec4(buffer, 1, n.SecondaryColor);
                return 8;

            case EffectNodeKind.CrossFade:
                WriteVec4(buffer, 0, new Vector4(p.Length > 0 ? p[0] : 0.5f, 0f, 0f, 0f));
                return 4;

            case EffectNodeKind.ArithmeticComposite:
                WriteVec4(buffer, 0, new Vector4(
                    p.Length > 0 ? p[0] : 0f,
                    p.Length > 1 ? p[1] : 1f,
                    p.Length > 2 ? p[2] : 1f,
                    p.Length > 3 ? p[3] : 0f));
                return 4;

            case EffectNodeKind.MaterialNoise:
                WriteVec4(buffer, 0, n.Color);
                WriteVec4(buffer, 1, new Vector4(
                    p.Length > 0 ? p[0] : 0.02f,
                    p.Length > 1 ? p[1] : 0f,
                    p.Length > 2 ? p[2] : 0f,
                    0f));
                return 8;

            case EffectNodeKind.SceneLighting:
                WriteVec4(buffer, 0, n.Color);
                WriteVec4(buffer, 1, n.SecondaryColor);
                WriteVec4(buffer, 2, new Vector4(
                    p.Length > 0 ? p[0] : 0.25f,
                    p.Length > 1 ? p[1] : 0.75f,
                    p.Length > 2 ? p[2] : 0.35f,
                    p.Length > 3 ? p[3] : 24f));
                return 12;

            case EffectNodeKind.YuvToRgb:
            {
                bool isP010 = n.Flag0 || (n.Inputs.Count == 1 && byId.TryGetValue(n.Inputs[0], out var src) && src.Kind == EffectNodeKind.PlanarYuv && src.Flag0);
                WriteVec4(buffer, 0, new Vector4((float)(int)n.YuvColorSpace, n.YuvFullRange ? 1f : 0f, isP010 ? 1f : 0f, 0f));
                return 4;
            }

            case EffectNodeKind.PqTonemap:
                WriteVec4(buffer, 0, new Vector4(n.PaperWhiteNits, n.HdrMaxNits, n.Flag0 ? 1f : 0f, 0f));
                return 4;

            case EffectNodeKind.GaussianBlur:
                buffer[0] = p.Length > 0 ? MathF.Max(p[0], 0f) : 3f;
                return 1;

            case EffectNodeKind.DualKawaseBlur:
                buffer[0] = p.Length > 0 ? MathF.Max(p[0], 0.5f) : 2f;
                return 1;

            case EffectNodeKind.BoxBlur:
                buffer[0] = p.Length > 0 ? MathF.Max(p[0], 0f) : 2f;
                return 1;

            case EffectNodeKind.DropShadow:
                WriteVec4(buffer, 0, new Vector4(p.Length > 0 ? MathF.Max(p[0], 0f) : 4f, 0f, 0f, 0f));
                WriteVec4(buffer, 1, n.Color);
                WriteVec4(buffer, 2, new Vector4(p.Length > 1 ? p[1] : 0f, p.Length > 2 ? p[2] : 4f, n.Flag0 ? 1f : 0f, 0f));
                return 12;

            case EffectNodeKind.ConvolveMatrix:
                if (p.Length < 25) return 0;
                Array.Clear(buffer, 0, 28);
                p[..25].CopyTo(buffer);
                WriteVec4(buffer, 7, new Vector4(p.Length > 25 ? p[25] : 1f, p.Length > 26 ? p[26] : 0f, n.Flag0 ? 1f : 0f, 0f));
                return 32;

            case EffectNodeKind.DisplacementMap:
                WriteVec4(buffer, 0, new Vector4(p.Length > 0 ? p[0] : 16f, p.Length > 1 ? p[1] : 16f, 0f, 0f));
                return 4;

            case EffectNodeKind.LiquidGlassRefraction:
            {
                static float P(ReadOnlySpan<float> span, int idx, float fallback) => idx < span.Length ? span[idx] : fallback;
                WriteVec4(buffer, 0, n.Color);
                WriteVec4(buffer, 1, n.SecondaryColor);
                WriteVec4(buffer, 2, new Vector4(P(p, 0, 20f), P(p, 1, 20f), P(p, 2, 20f), P(p, 3, 20f)));
                WriteVec4(buffer, 3, new Vector4(P(p, 4, 0.65f), P(p, 5, 0.22f), P(p, 6, 0.85f), P(p, 7, 0.9f)));
                WriteVec4(buffer, 4, new Vector4(P(p, 8, -1.1f), P(p, 9, 1.25f), P(p, 10, 18f), P(p, 11, (float)(int)n.GlassShapeKind)));
                WriteVec4(buffer, 5, new Vector4(P(p, 12, n.Flag0 ? 1f : 0f), P(p, 13, n.Flag1 ? 1f : 0f), P(p, 14, 0f), P(p, 15, 0f)));
                WriteVec4(buffer, 6, new Vector4(P(p, 16, 0f), P(p, 17, 0f), P(p, 18, 0f), P(p, 19, 0f)));
                WriteVec4(buffer, 7, new Vector4(P(p, 20, 0f), P(p, 21, 0f), P(p, 22, 0f), P(p, 23, 0f)));
                WriteVec4(buffer, 8, new Vector4(P(p, 24, 0f), P(p, 25, 0f), P(p, 26, 0f), P(p, 27, 0f)));
                WriteVec4(buffer, 9, new Vector4(P(p, 28, 14f), P(p, 29, 1f), P(p, 30, 18f), P(p, 31, 1.45f)));
                return 40;
            }

            case EffectNodeKind.ShaderTransition:
                WriteVec4(buffer, 0, new Vector4(
                    (float)(int)n.TransitionKind,
                    p.Length > 0 ? p[0] : 0f,
                    p.Length > 1 ? p[1] : 0.08f,
                    p.Length > 2 ? p[2] : 0f));
                WriteVec4(buffer, 1, new Vector4(
                    p.Length > 3 ? p[3] : 12f,
                    p.Length > 4 ? p[4] : (n.Flag0 ? 1f : 0f),
                    n.Inputs.Count >= 3 ? 1f : 0f,
                    0f));
                return 8;

            case EffectNodeKind.CustomWgslPass:
            {
                int vecCount = Math.Max(1, (p.Length + 3) / 4);
                int floatCount = vecCount * 4;
                if (buffer.Length < floatCount)
                {
                    buffer = new float[floatCount];
                }

                Array.Clear(buffer, 0, floatCount);
                p.CopyTo(buffer);
                return floatCount;
            }

            default:
                return 0;
        }
    }

    public static CompiledEffectGraph Compile(EffectGraphDefinition graph)
    {
        var errors = Validate(graph);
        if (errors.Count > 0)
        {
            throw new EffectGraphValidationException(errors);
        }

        var byId = new Dictionary<int, EffectNode>(graph.Nodes.Count);
        foreach (var node in graph.Nodes)
        {
            byId[node.Id] = node;
        }

        // 1. Reachability + deterministic topological sort from OutputNodeId.
        var reachable = new HashSet<int>();
        var topo = new List<int>();
        CollectTopo(graph.OutputNodeId, byId, reachable, topo);

        // 2. Compute per-node halo inflation bounds (backward from output).
        var nodeHalo = ComputeHaloBounds(graph.OutputNodeId, byId, topo);
        int totalHalo = 0;
        foreach (var h in nodeHalo.Values)
        {
            if (h > totalHalo)
            {
                totalHalo = h;
            }
        }

        // 3. Determine which nodes must materialize as pass outputs (pass partitioning).
        var materializedNodes = DetermineMaterializedNodes(graph.OutputNodeId, byId, topo);

        // 4. Emit logical passes (with pass fusion of maximal pointwise subgraphs).
        var logicalPasses = new List<LogicalPass>();
        var nodeToProducerPass = new Dictionary<int, int>();

        foreach (int nodeId in topo)
        {
            if (!materializedNodes.Contains(nodeId))
            {
                continue;
            }

            var node = byId[nodeId];
            if (node.Kind.IsSpatialBarrier())
            {
                EmitSpatialBarrierPasses(node, byId, nodeToProducerPass, nodeHalo, graph.OutputFormat, logicalPasses);
            }
            else
            {
                EmitFusedPointwisePass(node, byId, materializedNodes, nodeToProducerPass, nodeHalo, graph.OutputFormat, logicalPasses);
            }
        }

        // 5. Pooled Texture Lifetime Planner (interval coloring with shift + format compatibility).
        int slotCount = AssignPooledIntermediateSlots(logicalPasses);

        // 6. Compute canonical structural hash independent of dynamic uniform float values.
        (string cacheKey, ulong structuralHash) = ComputeStructuralKeyCore(graph, byId, topo);

        // 7. Build final immutable CompiledEffectPass list.
        var compiledPasses = new List<CompiledEffectPass>(logicalPasses.Count);
        for (int i = 0; i < logicalPasses.Count; i++)
        {
            var lp = logicalPasses[i];
            var inputs = new List<CompiledPassInput>(lp.Inputs.Count);
            for (int k = 0; k < lp.Inputs.Count; k++)
            {
                var inputRef = lp.Inputs[k];
                if (inputRef.ProducerPassIndex >= 0)
                {
                    int producerSlot = logicalPasses[inputRef.ProducerPassIndex].AssignedSlot;
                    inputs.Add(new CompiledPassInput(2 + k, CompiledInputSourceKind.IntermediateSlot, producerSlot));
                }
                else
                {
                    inputs.Add(new CompiledPassInput(2 + k, inputRef.ExternalKind, inputRef.ExternalSlot));
                }
            }

            compiledPasses.Add(new CompiledEffectPass(
                passIndex: i,
                label: lp.Label,
                wgslSource: lp.WgslSource,
                uniformByteSize: lp.UniformFloats.Length * sizeof(float),
                initialUniformData: lp.UniformFloats,
                uniformBindings: lp.UniformBindings,
                samplerMode: lp.SamplerMode,
                inputs: inputs,
                outputSlot: lp.AssignedSlot,
                downsampleShift: lp.DownsampleShift,
                haloPixels: lp.HaloPixels,
                targetFormat: lp.TargetFormat,
                fusedNodeIds: lp.FusedNodeIds));
        }

        return new CompiledEffectGraph(
            cacheKey,
            structuralHash,
            compiledPasses,
            slotCount,
            totalHalo,
            graph.OutputFormat,
            topo);
    }

    // =========================================================================
    // Validation
    // =========================================================================

    private static void ValidateNode(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        List<EffectValidationError> errors)
    {
        foreach (int inputId in node.Inputs)
        {
            if (!byId.ContainsKey(inputId))
            {
                errors.Add(new EffectValidationError(
                    "INPUT_NOT_FOUND",
                    node.Id,
                    $"Node {node.Id} ({node.Kind}) references missing input node {inputId}."));
            }
        }

        if (!IsFinite(node.Color) || !IsFinite(node.SecondaryColor) ||
            !float.IsFinite(node.HdrMaxNits) || !float.IsFinite(node.PaperWhiteNits))
        {
            errors.Add(new EffectValidationError("NON_FINITE_PARAM", node.Id, "Color or HDR parameters must be finite."));
        }

        var span = node.ParametersSpan;
        for (int i = 0; i < span.Length; i++)
        {
            if (!float.IsFinite(span[i]))
            {
                errors.Add(new EffectValidationError("NON_FINITE_PARAM", node.Id, $"Parameter[{i}] must be finite."));
                break;
            }
        }

        // Arity & kind-specific validation.
        switch (node.Kind)
        {
            case EffectNodeKind.Content:
            case EffectNodeKind.Backdrop:
            case EffectNodeKind.PlanarYuv:
            case EffectNodeKind.ColorSource:
                ExpectArity(node, 0, 0, errors);
                break;

            case EffectNodeKind.Image:
                ExpectArity(node, 0, 0, errors);
                if (node.ImageSlot < 0 || node.ImageSlot >= EffectGraphLimits.MaxExtraInputs)
                {
                    errors.Add(new EffectValidationError(
                        "INVALID_IMAGE_SLOT",
                        node.Id,
                        $"Image slot {node.ImageSlot} must be in [0, {EffectGraphLimits.MaxExtraInputs - 1}]."));
                }

                break;

            case EffectNodeKind.ShaderToyGlsl:
                ExpectArity(node, 0, 0, errors);
                if (string.IsNullOrWhiteSpace(node.CustomCode))
                {
                    errors.Add(new EffectValidationError("MISSING_CODE", node.Id, "ShaderToyGlsl requires GLSL source code."));
                }

                break;

            case EffectNodeKind.ColorMatrix:
                ExpectArity(node, 1, 1, errors);
                if (node.Parameters.Count < 20)
                {
                    errors.Add(new EffectValidationError("INVALID_COLOR_MATRIX", node.Id, "ColorMatrix requires 20 floats (5x4 matrix)."));
                }

                break;

            case EffectNodeKind.Tint:
            case EffectNodeKind.Saturation:
            case EffectNodeKind.Sepia:
            case EffectNodeKind.BrightnessContrast:
            case EffectNodeKind.Invert:
            case EffectNodeKind.LinearTransfer:
            case EffectNodeKind.LuminanceToAlpha:
            case EffectNodeKind.Opacity:
            case EffectNodeKind.MaterialNoise:
            case EffectNodeKind.SceneLighting:
            case EffectNodeKind.YuvToRgb:
            case EffectNodeKind.PqTonemap:
                ExpectArity(node, 1, 1, errors);
                break;

            case EffectNodeKind.CustomWgslExpr:
                ExpectArity(node, 1, 1, errors);
                if (string.IsNullOrWhiteSpace(node.CustomCode))
                {
                    errors.Add(new EffectValidationError("MISSING_CODE", node.Id, "CustomWgslExpr requires a WGSL expression."));
                }

                break;

            case EffectNodeKind.CrossFade:
            case EffectNodeKind.Blend:
            case EffectNodeKind.ArithmeticComposite:
            case EffectNodeKind.AlphaMask:
            case EffectNodeKind.DisplacementMap:
                ExpectArity(node, 2, 2, errors);
                break;

            case EffectNodeKind.GaussianBlur:
                ExpectArity(node, 1, 1, errors);
                if (node.Parameters.Count > 0 && node.Parameters[0] < 0f)
                {
                    errors.Add(new EffectValidationError("NEGATIVE_BLUR", node.Id, "GaussianBlur sigma must be >= 0."));
                }

                break;

            case EffectNodeKind.DualKawaseBlur:
                ExpectArity(node, 1, 1, errors);
                if (node.BlurIterations < 1 || node.BlurIterations > EffectGraphLimits.MaxDualKawaseIterations)
                {
                    errors.Add(new EffectValidationError(
                        "INVALID_ITERATIONS",
                        node.Id,
                        $"DualKawaseBlur iterations {node.BlurIterations} must be in [1, {EffectGraphLimits.MaxDualKawaseIterations}]."));
                }

                if (node.Parameters.Count > 0 && node.Parameters[0] < 0f)
                {
                    errors.Add(new EffectValidationError("NEGATIVE_BLUR", node.Id, "DualKawaseBlur radius must be >= 0."));
                }

                break;

            case EffectNodeKind.BoxBlur:
                ExpectArity(node, 1, 1, errors);
                if (node.Parameters.Count > 0 && node.Parameters[0] < 0f)
                {
                    errors.Add(new EffectValidationError("NEGATIVE_BLUR", node.Id, "BoxBlur radius must be >= 0."));
                }

                break;

            case EffectNodeKind.DropShadow:
                ExpectArity(node, 1, 1, errors);
                if (node.Parameters.Count > 0 && node.Parameters[0] < 0f)
                {
                    errors.Add(new EffectValidationError("NEGATIVE_BLUR", node.Id, "DropShadow sigma must be >= 0."));
                }

                break;

            case EffectNodeKind.ConvolveMatrix:
                ExpectArity(node, 1, 1, errors);
                if (node.Parameters.Count < EffectGraphLimits.MaxConvolveElements)
                {
                    errors.Add(new EffectValidationError("INVALID_KERNEL", node.Id, "ConvolveMatrix requires 25 kernel elements (5x5)."));
                }

                break;

            case EffectNodeKind.LiquidGlassRefraction:
                ExpectArity(node, 1, 1, errors);
                break;

            case EffectNodeKind.ShaderTransition:
                ExpectArity(node, 2, 3, errors);
                if (node.TransitionKind == EffectTransitionKind.CustomWgsl && string.IsNullOrWhiteSpace(node.CustomCode))
                {
                    errors.Add(new EffectValidationError("MISSING_CODE", node.Id, "CustomWgsl transition requires WGSL source code."));
                }

                break;

            case EffectNodeKind.CustomWgslPass:
                if (node.ExtraTextureCount < 0 || node.ExtraTextureCount > EffectGraphLimits.MaxExtraInputs)
                {
                    errors.Add(new EffectValidationError(
                        "INVALID_EXTRA_TEXTURES",
                        node.Id,
                        $"CustomWgslPass extraTextureCount {node.ExtraTextureCount} must be in [0, {EffectGraphLimits.MaxExtraInputs}]."));
                }

                ExpectArity(node, 1, EffectGraphLimits.MaxPassInputs, errors);
                if (string.IsNullOrWhiteSpace(node.CustomCode))
                {
                    errors.Add(new EffectValidationError("MISSING_CODE", node.Id, "CustomWgslPass requires WGSL source code."));
                }

                break;

            default:
                errors.Add(new EffectValidationError("UNKNOWN_NODE_KIND", node.Id, $"Unsupported node kind {node.Kind}."));
                break;
        }
    }

    private static void ExpectArity(EffectNode node, int min, int max, List<EffectValidationError> errors)
    {
        if (node.Inputs.Count < min || node.Inputs.Count > max)
        {
            errors.Add(new EffectValidationError(
                "INVALID_ARITY",
                node.Id,
                $"Node {node.Id} ({node.Kind}) expects {min}..{max} inputs, got {node.Inputs.Count}."));
        }
    }

    private static void ValidateAcyclicAndDepth(
        EffectGraphDefinition graph,
        Dictionary<int, EffectNode> byId,
        List<EffectValidationError> errors)
    {
        // 0 = unvisited, 1 = visiting, 2 = visited
        var state = new Dictionary<int, int>(byId.Count);
        var depth = new Dictionary<int, int>(byId.Count);
        bool cycleFound = false;

        int Dfs(int nodeId)
        {
            if (state.TryGetValue(nodeId, out int s))
            {
                if (s == 1)
                {
                    cycleFound = true;
                    errors.Add(new EffectValidationError("CYCLE_DETECTED", nodeId, $"Cycle detected involving node {nodeId}."));
                    return 0;
                }

                return depth[nodeId];
            }

            state[nodeId] = 1;
            int maxChildDepth = 0;
            var node = byId[nodeId];
            for (int i = 0; i < node.Inputs.Count; i++)
            {
                int childDepth = Dfs(node.Inputs[i]);
                if (childDepth > maxChildDepth)
                {
                    maxChildDepth = childDepth;
                }
            }

            state[nodeId] = 2;
            int d = maxChildDepth + 1;
            depth[nodeId] = d;
            return d;
        }

        int maxDepth = 0;
        foreach (var node in graph.Nodes)
        {
            int d = Dfs(node.Id);
            if (d > maxDepth)
            {
                maxDepth = d;
            }
        }

        if (!cycleFound && maxDepth > EffectGraphLimits.MaxDepth)
        {
            errors.Add(new EffectValidationError(
                "MAX_DEPTH_EXCEEDED",
                graph.OutputNodeId,
                $"Effect graph depth {maxDepth} exceeds maximum {EffectGraphLimits.MaxDepth}."));
        }
    }

    private static bool IsFinite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);

    private static void CollectTopo(
        int nodeId,
        Dictionary<int, EffectNode> byId,
        HashSet<int> visited,
        List<int> topo)
    {
        if (!visited.Add(nodeId))
        {
            return;
        }

        var node = byId[nodeId];
        for (int i = 0; i < node.Inputs.Count; i++)
        {
            CollectTopo(node.Inputs[i], byId, visited, topo);
        }

        topo.Add(nodeId);
    }

    // =========================================================================
    // Halo Inflation Planner
    // =========================================================================

    private static Dictionary<int, int> ComputeHaloBounds(
        int outputNodeId,
        Dictionary<int, EffectNode> byId,
        List<int> topo)
    {
        var halo = new Dictionary<int, int>(topo.Count);
        foreach (int id in topo)
        {
            halo[id] = 0;
        }

        halo[outputNodeId] = 0;

        // Propagate backwards from output to inputs.
        for (int i = topo.Count - 1; i >= 0; i--)
        {
            int id = topo[i];
            var node = byId[id];
            int selfHalo = halo[id];
            int added = ComputeNodeLocalHalo(node);
            int upstreamHalo = selfHalo + added;

            for (int k = 0; k < node.Inputs.Count; k++)
            {
                int inId = node.Inputs[k];
                if (upstreamHalo > halo[inId])
                {
                    halo[inId] = upstreamHalo;
                }
            }
        }

        return halo;
    }

    private static int ComputeNodeLocalHalo(EffectNode node)
    {
        var p = node.ParametersSpan;
        return node.Kind switch
        {
            EffectNodeKind.GaussianBlur => p.Length > 0 ? (int)MathF.Ceiling(3f * MathF.Max(p[0], 0f)) : 0,
            EffectNodeKind.DualKawaseBlur => p.Length > 0
                ? (int)MathF.Ceiling(MathF.Max(p[0], 0f) * (1 << Math.Clamp(node.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations)))
                : 0,
            EffectNodeKind.BoxBlur => p.Length > 0 ? (int)MathF.Ceiling(MathF.Max(p[0], 0f)) : 0,
            EffectNodeKind.DropShadow =>
                (p.Length > 0 ? (int)MathF.Ceiling(3f * MathF.Max(p[0], 0f)) : 0) +
                (p.Length >= 3 ? (int)MathF.Ceiling(MathF.Max(MathF.Abs(p[1]), MathF.Abs(p[2]))) : 0),
            EffectNodeKind.ConvolveMatrix => 2,
            EffectNodeKind.DisplacementMap =>
                p.Length >= 2 ? (int)MathF.Ceiling(MathF.Max(MathF.Abs(p[0]), MathF.Abs(p[1]))) : 0,
            EffectNodeKind.LiquidGlassRefraction =>
                p.Length >= 5 ? (int)MathF.Ceiling(MathF.Abs(p[4]) * 32f) : 16,
            EffectNodeKind.ShaderTransition when node.TransitionKind == EffectTransitionKind.BlurCrossFade =>
                p.Length >= 4 ? (int)MathF.Ceiling(MathF.Max(p[3], 4f)) : 12,
            _ => 0
        };
    }

    // =========================================================================
    // Pass-Fusion Partitioning
    // =========================================================================

    private static bool IsDirectTextureSource(EffectNode node) =>
        node.Kind is EffectNodeKind.Content or EffectNodeKind.Backdrop or EffectNodeKind.Image;

    private static HashSet<int> DetermineMaterializedNodes(
        int outputNodeId,
        Dictionary<int, EffectNode> byId,
        List<int> topo)
    {
        var materialized = new HashSet<int> { outputNodeId };

        // Any spatial barrier produces a pass output, and any non-texture-source input to a
        // spatial barrier must also materialize before the spatial barrier reads it.
        foreach (int id in topo)
        {
            var node = byId[id];
            if (node.Kind.IsSpatialBarrier())
            {
                materialized.Add(id);
                for (int k = 0; k < node.Inputs.Count; k++)
                {
                    int inId = node.Inputs[k];
                    if (!IsDirectTextureSource(byId[inId]))
                    {
                        materialized.Add(inId);
                    }
                }
            }
        }

        // If a fused pass would contain more than one ShaderToyGlsl node (both define fn mainImage),
        // materialize each ShaderToyGlsl node to avoid WGSL symbol collision.
        int shaderToyCount = 0;
        foreach (int id in topo)
        {
            if (byId[id].Kind == EffectNodeKind.ShaderToyGlsl)
            {
                shaderToyCount++;
            }
        }

        if (shaderToyCount > 1)
        {
            foreach (int id in topo)
            {
                if (byId[id].Kind == EffectNodeKind.ShaderToyGlsl)
                {
                    materialized.Add(id);
                }
            }
        }

        return materialized;
    }

    private sealed class PassInputRef
    {
        public CompiledInputSourceKind ExternalKind;
        public int ExternalSlot;
        public int ProducerPassIndex = -1;

        public bool Matches(PassInputRef other) =>
            ProducerPassIndex == other.ProducerPassIndex &&
            ExternalKind == other.ExternalKind &&
            ExternalSlot == other.ExternalSlot;
    }

    private sealed class LogicalPass
    {
        public string Label = string.Empty;
        public string WgslSource = string.Empty;
        public float[] UniformFloats = Array.Empty<float>();
        public List<EffectUniformBinding> UniformBindings = new();
        public EffectSamplerMode SamplerMode = EffectSamplerMode.LinearClamp;
        public List<PassInputRef> Inputs = new();
        public int DownsampleShift;
        public int HaloPixels;
        public EffectPixelFormat TargetFormat;
        public List<int> FusedNodeIds = new();
        public int AssignedSlot = -1;
        public bool WritesFinalOutput;
    }

    private static PassInputRef ResolveMaterializedInput(
        int nodeId,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass)
    {
        if (nodeToProducerPass.TryGetValue(nodeId, out int producerPass))
        {
            return new PassInputRef
            {
                ExternalKind = CompiledInputSourceKind.IntermediateSlot,
                ExternalSlot = -1,
                ProducerPassIndex = producerPass
            };
        }

        var node = byId[nodeId];
        return node.Kind switch
        {
            EffectNodeKind.Content => new PassInputRef { ExternalKind = CompiledInputSourceKind.Content, ExternalSlot = 0 },
            EffectNodeKind.Backdrop => new PassInputRef { ExternalKind = CompiledInputSourceKind.Backdrop, ExternalSlot = 0 },
            EffectNodeKind.Image => new PassInputRef { ExternalKind = CompiledInputSourceKind.ChildImage, ExternalSlot = node.ImageSlot },
            _ => throw new InvalidOperationException($"Input node {nodeId} ({node.Kind}) was not materialized before spatial consumer.")
        };
    }

    private static int AddOrGetTextureInput(List<PassInputRef> passInputs, PassInputRef candidate)
    {
        for (int i = 0; i < passInputs.Count; i++)
        {
            if (passInputs[i].Matches(candidate))
            {
                return i;
            }
        }

        if (passInputs.Count >= EffectGraphLimits.MaxPassInputs)
        {
            throw new InvalidOperationException($"Pass exceeded maximum texture inputs ({EffectGraphLimits.MaxPassInputs}).");
        }

        passInputs.Add(candidate);
        return passInputs.Count - 1;
    }

    // =========================================================================
    // Fused Pointwise Pass Emission
    // =========================================================================

    private static void EmitFusedPointwisePass(
        EffectNode rootNode,
        Dictionary<int, EffectNode> byId,
        HashSet<int> materializedNodes,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        int passIndex = logicalPasses.Count;

        // Collect all unfused upstream nodes into this single fused pass in topological order.
        var subgraphVisited = new HashSet<int>();
        var subgraphOrder = new List<int>();
        void CollectSubgraph(int id)
        {
            if (!subgraphVisited.Add(id))
            {
                return;
            }

            if (id != rootNode.Id && materializedNodes.Contains(id))
            {
                // Already produced by an earlier pass — boundary!
                return;
            }

            var n = byId[id];
            for (int i = 0; i < n.Inputs.Count; i++)
            {
                CollectSubgraph(n.Inputs[i]);
            }

            subgraphOrder.Add(id);
        }

        CollectSubgraph(rootNode.Id);

        // Identify PlanarYuv nodes that feed directly into YuvToRgb inside this fused pass
        // so we avoid double YUV->RGB conversion.
        var planarFedIntoYuvToRgb = new HashSet<int>();
        foreach (int id in subgraphOrder)
        {
            var n = byId[id];
            if (n.Kind == EffectNodeKind.YuvToRgb && n.Inputs.Count == 1 && byId[n.Inputs[0]].Kind == EffectNodeKind.PlanarYuv)
            {
                planarFedIntoYuvToRgb.Add(n.Inputs[0]);
            }
        }

        var passInputs = new List<PassInputRef>();
        var uniformVec4s = new List<Vector4>();
        var bindings = new List<EffectUniformBinding>();
        var helpersNeeded = new HashSet<string>(StringComparer.Ordinal);
        string? shaderToyHelperWgsl = null;
        EffectSamplerMode passSampler = EffectSamplerMode.LinearClamp;
        bool samplerPicked = false;

        int AllocUniformVec4s(EffectNode n, ReadOnlySpan<Vector4> values)
        {
            int vec4Offset = uniformVec4s.Count;
            for (int i = 0; i < values.Length; i++)
            {
                uniformVec4s.Add(values[i]);
            }

            bindings.Add(new EffectUniformBinding(
                Name: n.Name,
                NodeId: n.Id,
                PassIndex: passIndex,
                Vec4Offset: vec4Offset,
                Vec4Count: values.Length,
                FloatOffset: 4 + vec4Offset * 4, // +4 for viewport vec4
                FloatCount: values.Length * 4));
            return vec4Offset;
        }

        string ResolveInputExpr(int inputNodeId)
        {
            if (subgraphOrder.Contains(inputNodeId))
            {
                return $"v_{inputNodeId}";
            }

            // Boundary input produced by an earlier pass.
            var inputRef = ResolveMaterializedInput(inputNodeId, byId, nodeToProducerPass);
            int texIdx = AddOrGetTextureInput(passInputs, inputRef);
            return $"textureSampleLevel(u_tex{texIdx}, u_sampler, uv, 0.0)";
        }

        var body = new StringBuilder();
        foreach (int id in subgraphOrder)
        {
            var n = byId[id];
            if (!samplerPicked && n.Kind is EffectNodeKind.Content or EffectNodeKind.Backdrop or EffectNodeKind.Image or EffectNodeKind.PlanarYuv)
            {
                passSampler = n.SamplerMode;
                samplerPicked = true;
            }

            switch (n.Kind)
            {
                case EffectNodeKind.Content:
                {
                    int tex = AddOrGetTextureInput(passInputs, new PassInputRef { ExternalKind = CompiledInputSourceKind.Content, ExternalSlot = 0 });
                    body.AppendLine($"    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{tex}, u_sampler, uv, 0.0);");
                    break;
                }

                case EffectNodeKind.Backdrop:
                {
                    int tex = AddOrGetTextureInput(passInputs, new PassInputRef { ExternalKind = CompiledInputSourceKind.Backdrop, ExternalSlot = 0 });
                    body.AppendLine($"    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{tex}, u_sampler, uv, 0.0);");
                    break;
                }

                case EffectNodeKind.Image:
                {
                    int tex = AddOrGetTextureInput(passInputs, new PassInputRef { ExternalKind = CompiledInputSourceKind.ChildImage, ExternalSlot = n.ImageSlot });
                    body.AppendLine($"    let v_{id}: vec4<f32> = textureSampleLevel(u_tex{tex}, u_sampler, uv, 0.0);");
                    break;
                }

                case EffectNodeKind.PlanarYuv:
                {
                    int yTex = AddOrGetTextureInput(passInputs, new PassInputRef { ExternalKind = CompiledInputSourceKind.PlanarLuma, ExternalSlot = 0 });
                    int uvTex = AddOrGetTextureInput(passInputs, new PassInputRef { ExternalKind = CompiledInputSourceKind.PlanarChroma, ExternalSlot = 1 });
                    int u = AllocUniformVec4s(n, new[]
                    {
                        new Vector4((float)(int)n.YuvColorSpace, (float)(int)n.TransferFunction, n.YuvFullRange ? 1f : 0f, n.Flag0 ? 1f : 0f),
                        new Vector4(n.PaperWhiteNits, n.HdrMaxNits, 1f, 0f)
                    });
                    body.AppendLine($"    let y_raw_{id}: f32 = textureSampleLevel(u_tex{yTex}, u_sampler, uv, 0.0).r;");
                    body.AppendLine($"    let uv_raw_{id}: vec2<f32> = textureSampleLevel(u_tex{uvTex}, u_sampler, uv, 0.0).rg;");
                    if (planarFedIntoYuvToRgb.Contains(id))
                    {
                        body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(y_raw_{id}, uv_raw_{id}.x, uv_raw_{id}.y, 1.0);");
                    }
                    else
                    {
                        helpersNeeded.Add("yuv");
                        body.AppendLine($"    let rgb_{id}: vec3<f32> = eg_ycbcr_to_rgb(y_raw_{id}, uv_raw_{id}.x, uv_raw_{id}.y, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].z + 0.5), u32(u_pass.p[{u}].w + 0.5));");
                        body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(rgb_{id}, 1.0);");
                    }

                    break;
                }

                case EffectNodeKind.ColorSource:
                {
                    int u = AllocUniformVec4s(n, new[] { n.Color });
                    body.AppendLine($"    let v_{id}: vec4<f32> = u_pass.p[{u}];");
                    break;
                }

                case EffectNodeKind.ShaderToyGlsl:
                {
                    var p = n.ParametersSpan;
                    float time = p.Length > 0 ? p[0] : 0f;
                    float dt = p.Length > 1 ? p[1] : (1f / 60f);
                    float frame = p.Length > 2 ? p[2] : 0f;
                    float fps = p.Length > 3 ? p[3] : 60f;
                    Vector4 mouse = p.Length >= 8 ? new Vector4(p[4], p[5], p[6], p[7]) : Vector4.Zero;
                    int u = AllocUniformVec4s(n, new[]
                    {
                        new Vector4(time, dt, frame, fps),
                        mouse
                    });
                    string glsl = n.CustomCode!;
                    string translated = ShaderToyTranspiler.IsGlsl(glsl)
                        ? ShaderToyTranspiler.Translate(glsl)
                        : glsl;
                    shaderToyHelperWgsl = translated;
                    helpersNeeded.Add("shadertoy");
                    body.AppendLine($"    inputs.iResolution = vec3<f32>(dims.x, dims.y, 1.0);");
                    body.AppendLine($"    inputs.iTime = u_pass.p[{u}].x;");
                    body.AppendLine($"    inputs.iTimeDelta = u_pass.p[{u}].y;");
                    body.AppendLine($"    inputs.iFrame = i32(u_pass.p[{u}].z);");
                    body.AppendLine($"    inputs.iFrameRate = u_pass.p[{u}].w;");
                    body.AppendLine($"    inputs.iMouse = u_pass.p[{u + 1}];");
                    body.AppendLine($"    inputs.iDate = vec4<f32>(2027.0, 1.0, 1.0, u_pass.p[{u}].x);");
                    body.AppendLine($"    let v_{id}: vec4<f32> = mainImage(vec2<f32>(uv.x * dims.x, (1.0 - uv.y) * dims.y));");
                    break;
                }

                case EffectNodeKind.ColorMatrix:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    var p = n.ParametersSpan;
                    int u = AllocUniformVec4s(n, new[]
                    {
                        new Vector4(p[0], p[1], p[2], p[3]),
                        new Vector4(p[4], p[5], p[6], p[7]),
                        new Vector4(p[8], p[9], p[10], p[11]),
                        new Vector4(p[12], p[13], p[14], p[15]),
                        new Vector4(p[16], p[17], p[18], p[19])
                    });
                    helpersNeeded.Add("color_matrix");
                    string premulFlag = n.Flag0 ? "true" : "false";
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_color_matrix({src}, u_pass.p[{u}], u_pass.p[{u + 1}], u_pass.p[{u + 2}], u_pass.p[{u + 3}], u_pass.p[{u + 4}], {premulFlag});");
                    break;
                }

                case EffectNodeKind.Tint:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float amount = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { n.Color, new Vector4(amount, 0f, 0f, 0f) });
                    body.AppendLine($"    let tint_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let tint_w_{id}: f32 = clamp(u_pass.p[{u}].a * u_pass.p[{u + 1}].x, 0.0, 1.0);");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(mix(tint_in_{id}.rgb, u_pass.p[{u}].rgb * tint_in_{id}.a, tint_w_{id}), tint_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.Saturation:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float sat = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(sat, 0f, 0f, 0f) });
                    helpersNeeded.Add("saturation");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_saturation({src}, u_pass.p[{u}].x);");
                    break;
                }

                case EffectNodeKind.Sepia:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float amt = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(amt, 0f, 0f, 0f) });
                    helpersNeeded.Add("sepia");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_sepia({src}, u_pass.p[{u}].x);");
                    break;
                }

                case EffectNodeKind.BrightnessContrast:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float br = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 0f;
                    float ct = n.ParametersSpan.Length > 1 ? n.ParametersSpan[1] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(br, ct, 0f, 0f) });
                    helpersNeeded.Add("brightness_contrast");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_brightness_contrast({src}, u_pass.p[{u}].x, u_pass.p[{u}].y);");
                    break;
                }

                case EffectNodeKind.Invert:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float amt = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(amt, 0f, 0f, 0f) });
                    helpersNeeded.Add("invert");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_invert({src}, u_pass.p[{u}].x);");
                    break;
                }

                case EffectNodeKind.LinearTransfer:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    int u = AllocUniformVec4s(n, new[] { n.Color, n.SecondaryColor });
                    helpersNeeded.Add("linear_transfer");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_linear_transfer({src}, u_pass.p[{u}], u_pass.p[{u + 1}]);");
                    break;
                }

                case EffectNodeKind.LuminanceToAlpha:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    body.AppendLine($"    let lta_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let lta_a_{id}: f32 = clamp(dot(lta_in_{id}.rgb, vec3<f32>(0.2126, 0.7152, 0.0722)), 0.0, 1.0);");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(0.0, 0.0, 0.0, lta_a_{id});");
                    break;
                }

                case EffectNodeKind.Opacity:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float op = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(op, 0f, 0f, 0f) });
                    body.AppendLine($"    let v_{id}: vec4<f32> = {src} * clamp(u_pass.p[{u}].x, 0.0, 1.0);");
                    break;
                }

                case EffectNodeKind.CrossFade:
                {
                    string srcA = ResolveInputExpr(n.Inputs[0]);
                    string srcB = ResolveInputExpr(n.Inputs[1]);
                    float w = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 0.5f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(w, 0f, 0f, 0f) });
                    body.AppendLine($"    let v_{id}: vec4<f32> = mix({srcA}, {srcB}, clamp(u_pass.p[{u}].x, 0.0, 1.0));");
                    break;
                }

                case EffectNodeKind.Blend:
                {
                    string dst = ResolveInputExpr(n.Inputs[0]);
                    string src = ResolveInputExpr(n.Inputs[1]);
                    float op = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(op, 0f, 0f, 0f) });
                    helpersNeeded.Add("blend");
                    int mode = (int)n.BlendMode;
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_blend({dst}, {src}, {mode}u, clamp(u_pass.p[{u}].x, 0.0, 1.0), frag_pos);");
                    break;
                }

                case EffectNodeKind.ArithmeticComposite:
                {
                    string srcA = ResolveInputExpr(n.Inputs[0]);
                    string srcB = ResolveInputExpr(n.Inputs[1]);
                    var p = n.ParametersSpan;
                    Vector4 k = new(
                        p.Length > 0 ? p[0] : 0f,
                        p.Length > 1 ? p[1] : 1f,
                        p.Length > 2 ? p[2] : 1f,
                        p.Length > 3 ? p[3] : 0f);
                    int u = AllocUniformVec4s(n, new[] { k });
                    body.AppendLine($"    let ac_a_{id}: vec4<f32> = {srcA};");
                    body.AppendLine($"    let ac_b_{id}: vec4<f32> = {srcB};");
                    body.AppendLine($"    let ac_k_{id}: vec4<f32> = u_pass.p[{u}];");
                    body.AppendLine($"    let ac_raw_{id}: vec4<f32> = ac_k_{id}.x * ac_a_{id} * ac_b_{id} + ac_k_{id}.y * ac_a_{id} + ac_k_{id}.z * ac_b_{id} + vec4<f32>(ac_k_{id}.w);");
                    body.AppendLine(n.Flag0
                        ? $"    let v_{id}: vec4<f32> = clamp(ac_raw_{id}, vec4<f32>(0.0), vec4<f32>(1.0));"
                        : $"    let v_{id}: vec4<f32> = ac_raw_{id};");
                    break;
                }

                case EffectNodeKind.AlphaMask:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    string mask = ResolveInputExpr(n.Inputs[1]);
                    body.AppendLine($"    let am_m_{id}: f32 = clamp({mask}.a, 0.0, 1.0);");
                    body.AppendLine(n.Flag0
                        ? $"    let v_{id}: vec4<f32> = {src} * (1.0 - am_m_{id});"
                        : $"    let v_{id}: vec4<f32> = {src} * am_m_{id};");
                    break;
                }

                case EffectNodeKind.MaterialNoise:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    var p = n.ParametersSpan;
                    float op = p.Length > 0 ? p[0] : 0.02f;
                    float ox = p.Length > 1 ? p[1] : 0f;
                    float oy = p.Length > 2 ? p[2] : 0f;
                    int u = AllocUniformVec4s(n, new[] { n.Color, new Vector4(op, ox, oy, 0f) });
                    helpersNeeded.Add("noise");
                    body.AppendLine($"    let mn_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let mn_op_{id}: f32 = clamp(u_pass.p[{u + 1}].x, 0.0, 1.0);");
                    body.AppendLine($"    let mn_val_{id}: f32 = eg_hash_noise(frag_pos + u_pass.p[{u + 1}].yz);");
                    body.AppendLine($"    let mn_src_{id}: vec4<f32> = vec4<f32>(u_pass.p[{u}].rgb * mn_val_{id} * mn_op_{id}, mn_op_{id});");
                    body.AppendLine($"    let v_{id}: vec4<f32> = mn_src_{id} + mn_in_{id} * (1.0 - mn_src_{id}.a);");
                    break;
                }

                case EffectNodeKind.SceneLighting:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    var p = n.ParametersSpan;
                    Vector4 coeffs = new(
                        p.Length > 0 ? p[0] : 0.25f,
                        p.Length > 1 ? p[1] : 0.75f,
                        p.Length > 2 ? p[2] : 0.35f,
                        p.Length > 3 ? p[3] : 24f);
                    int u = AllocUniformVec4s(n, new[] { n.Color, n.SecondaryColor, coeffs });
                    helpersNeeded.Add("lighting");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_scene_lighting({src}, u_pass.p[{u}].rgb, u_pass.p[{u + 1}].xyz, u_pass.p[{u + 2}]);");
                    break;
                }

                case EffectNodeKind.YuvToRgb:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    bool isP010 = n.Flag0 || (byId[n.Inputs[0]].Kind == EffectNodeKind.PlanarYuv && byId[n.Inputs[0]].Flag0);
                    int u = AllocUniformVec4s(n, new[] { new Vector4((float)(int)n.YuvColorSpace, n.YuvFullRange ? 1f : 0f, isP010 ? 1f : 0f, 0f) });
                    helpersNeeded.Add("yuv");
                    body.AppendLine($"    let yuv_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(eg_ycbcr_to_rgb(yuv_in_{id}.r, yuv_in_{id}.g, yuv_in_{id}.b, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].y + 0.5), u32(u_pass.p[{u}].z + 0.5)), yuv_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.PqTonemap:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    int u = AllocUniformVec4s(n, new[] { new Vector4(n.PaperWhiteNits, n.HdrMaxNits, n.Flag0 ? 1f : 0f, 0f) });
                    helpersNeeded.Add("pq");
                    body.AppendLine($"    let v_{id}: vec4<f32> = eg_pq_tonemap({src}, u_pass.p[{u}].x, u_pass.p[{u}].y, u_pass.p[{u}].z > 0.5);");
                    break;
                }

                case EffectNodeKind.CustomWgslExpr:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    int u = AllocUniformVec4s(n, new[] { n.Color, n.SecondaryColor });
                    if (n.CustomCode!.Contains("eg_rounded_rect_coverage", StringComparison.Ordinal))
                    {
                        helpersNeeded.Add("rounded_rect");
                    }

                    body.AppendLine($"    var v_{id}: vec4<f32> = vec4<f32>(0.0);");
                    body.AppendLine("    {");
                    body.AppendLine($"        let src: vec4<f32> = {src};");
                    body.AppendLine($"        let p0: vec4<f32> = u_pass.p[{u}];");
                    body.AppendLine($"        let p1: vec4<f32> = u_pass.p[{u + 1}];");
                    body.AppendLine($"        v_{id} = ({n.CustomCode});");
                    body.AppendLine("    }");
                    break;
                }

                default:
                    throw new InvalidOperationException($"Unexpected node kind {n.Kind} inside pointwise fused pass.");
            }
        }

        // Ensure at least 1 primary texture binding exists in the pass layout.
        if (passInputs.Count == 0)
        {
            passInputs.Add(new PassInputRef { ExternalKind = CompiledInputSourceKind.Content, ExternalSlot = 0 });
        }

        if (uniformVec4s.Count == 0)
        {
            uniformVec4s.Add(Vector4.Zero);
        }

        var wgsl = new StringBuilder();
        EmitStandardHeader(wgsl, uniformVec4s.Count, passInputs.Count);
        EmitHelpers(wgsl, helpersNeeded, shaderToyHelperWgsl);
        string fusedBody = body.ToString() + $"    return v_{rootNode.Id};";
        string fusedPass = GetPassTemplate("PASS_FUSED_TEMPLATE")
            .Replace("fn fs_fused_template(", "fn fs_main(", StringComparison.Ordinal)
            .Replace("    // @slot:FUSED_BODY\n    return vec4<f32>(0.0);", fusedBody.TrimEnd('\r', '\n'), StringComparison.Ordinal);
        wgsl.AppendLine(fusedPass);

        var lp = new LogicalPass
        {
            Label = $"FusedPass_{passIndex}_{rootNode.Name}",
            WgslSource = wgsl.ToString(),
            UniformFloats = PackUniformFloats(uniformVec4s),
            UniformBindings = bindings,
            SamplerMode = passSampler,
            Inputs = passInputs,
            DownsampleShift = 0,
            HaloPixels = nodeHalo[rootNode.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = subgraphOrder
        };

        logicalPasses.Add(lp);
        nodeToProducerPass[rootNode.Id] = passIndex;
    }

    // =========================================================================
    // Spatial Barrier Pass Emission
    // =========================================================================

    private static void EmitSpatialBarrierPasses(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        switch (node.Kind)
        {
            case EffectNodeKind.GaussianBlur:
                EmitGaussianBlurPasses(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.DualKawaseBlur:
                EmitDualKawasePasses(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.BoxBlur:
                EmitBoxBlurPasses(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.DropShadow:
                EmitDropShadowPasses(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.ConvolveMatrix:
                EmitConvolveMatrixPass(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.DisplacementMap:
                EmitDisplacementMapPass(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.LiquidGlassRefraction:
                EmitLiquidGlassPass(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.ShaderTransition:
                EmitTransitionPass(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            case EffectNodeKind.CustomWgslPass:
                EmitCustomWgslPass(node, byId, nodeToProducerPass, nodeHalo, targetFormat, logicalPasses);
                break;

            default:
                throw new InvalidOperationException($"Unsupported spatial barrier kind {node.Kind}.");
        }
    }

    private static void EmitGaussianBlurPasses(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        float sigma = node.ParametersSpan.Length > 0 ? MathF.Max(node.ParametersSpan[0], 0f) : 3f;
        var inputRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        string wgsl = BuildSeparableGaussianWgsl();

        // Horizontal pass
        int passH = logicalPasses.Count;
        var uniformsH = new List<Vector4> { new(sigma, 1f, 0f, 0f) };
        logicalPasses.Add(new LogicalPass
        {
            Label = $"GaussianBlurH_{node.Name}",
            WgslSource = wgsl,
            UniformFloats = PackUniformFloats(uniformsH),
            UniformBindings = new List<EffectUniformBinding>
            {
                new(node.Name, node.Id, passH, 0, 1, 4, 1)
            },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef> { inputRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        // Vertical pass
        int passV = logicalPasses.Count;
        var uniformsV = new List<Vector4> { new(sigma, 0f, 1f, 0f) };
        logicalPasses.Add(new LogicalPass
        {
            Label = $"GaussianBlurV_{node.Name}",
            WgslSource = wgsl,
            UniformFloats = PackUniformFloats(uniformsV),
            UniformBindings = new List<EffectUniformBinding>
            {
                new(node.Name, node.Id, passV, 0, 1, 4, 1)
            },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef>
            {
                new() { ExternalKind = CompiledInputSourceKind.IntermediateSlot, ExternalSlot = -1, ProducerPassIndex = passH }
            },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = passV;
    }

    private static void EmitDualKawasePasses(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        float radius = node.ParametersSpan.Length > 0 ? MathF.Max(node.ParametersSpan[0], 0.5f) : 2f;
        int iterations = Math.Clamp(node.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations);
        var currentInput = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        string wgsl = BuildDualKawaseWgsl();
        int lastPassIndex = -1;

        // Downsample chain: shift 1 .. iterations
        for (int i = 1; i <= iterations; i++)
        {
            int idx = logicalPasses.Count;
            var u = new List<Vector4> { new(radius, 0f, (float)i, 0f) };
            logicalPasses.Add(new LogicalPass
            {
                Label = $"DualKawaseDown{i}_{node.Name}",
                WgslSource = wgsl,
                UniformFloats = PackUniformFloats(u),
                UniformBindings = new List<EffectUniformBinding>
                {
                    new(node.Name, node.Id, idx, 0, 1, 4, 1)
                },
                SamplerMode = node.SamplerMode,
                Inputs = new List<PassInputRef> { currentInput },
                DownsampleShift = i,
                HaloPixels = nodeHalo[node.Id],
                TargetFormat = targetFormat,
                FusedNodeIds = new List<int> { node.Id }
            });
            currentInput = new PassInputRef
            {
                ExternalKind = CompiledInputSourceKind.IntermediateSlot,
                ExternalSlot = -1,
                ProducerPassIndex = idx
            };
            lastPassIndex = idx;
        }

        // Upsample chain: shift (iterations - 1) .. 0
        for (int j = iterations - 1; j >= 0; j--)
        {
            int idx = logicalPasses.Count;
            var u = new List<Vector4> { new(radius, 1f, (float)j, 0f) };
            logicalPasses.Add(new LogicalPass
            {
                Label = $"DualKawaseUp{j}_{node.Name}",
                WgslSource = wgsl,
                UniformFloats = PackUniformFloats(u),
                UniformBindings = new List<EffectUniformBinding>
                {
                    new(node.Name, node.Id, idx, 0, 1, 4, 1)
                },
                SamplerMode = node.SamplerMode,
                Inputs = new List<PassInputRef> { currentInput },
                DownsampleShift = j,
                HaloPixels = nodeHalo[node.Id],
                TargetFormat = targetFormat,
                FusedNodeIds = new List<int> { node.Id }
            });
            currentInput = new PassInputRef
            {
                ExternalKind = CompiledInputSourceKind.IntermediateSlot,
                ExternalSlot = -1,
                ProducerPassIndex = idx
            };
            lastPassIndex = idx;
        }

        nodeToProducerPass[node.Id] = lastPassIndex;
    }

    private static void EmitBoxBlurPasses(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        float radius = node.ParametersSpan.Length > 0 ? MathF.Max(node.ParametersSpan[0], 0f) : 2f;
        var inputRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        string wgsl = BuildSeparableBoxBlurWgsl();

        int passH = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"BoxBlurH_{node.Name}",
            WgslSource = wgsl,
            UniformFloats = PackUniformFloats(new List<Vector4> { new(radius, 1f, 0f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passH, 0, 1, 4, 1) },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef> { inputRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        int passV = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"BoxBlurV_{node.Name}",
            WgslSource = wgsl,
            UniformFloats = PackUniformFloats(new List<Vector4> { new(radius, 0f, 1f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passV, 0, 1, 4, 1) },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef>
            {
                new() { ExternalKind = CompiledInputSourceKind.IntermediateSlot, ExternalSlot = -1, ProducerPassIndex = passH }
            },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = passV;
    }

    private static void EmitDropShadowPasses(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var p = node.ParametersSpan;
        float sigma = p.Length > 0 ? MathF.Max(p[0], 0f) : 4f;
        float dx = p.Length > 1 ? p[1] : 0f;
        float dy = p.Length > 2 ? p[2] : 4f;
        var inputRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        string blurWgsl = BuildSeparableGaussianWgsl();

        // Bind only scalar sigma (FloatCount = 1) on blur passes so updating DropShadow uniforms
        // never clobbers the horizontal (1, 0) / vertical (0, 1) blur direction vectors.
        int passH = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DropShadowBlurH_{node.Name}",
            WgslSource = blurWgsl,
            UniformFloats = PackUniformFloats(new List<Vector4> { new(sigma, 1f, 0f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name + "_blur", node.Id, passH, 0, 1, 4, 1) },
            SamplerMode = EffectSamplerMode.LinearClamp,
            Inputs = new List<PassInputRef> { inputRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        int passV = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DropShadowBlurV_{node.Name}",
            WgslSource = blurWgsl,
            UniformFloats = PackUniformFloats(new List<Vector4> { new(sigma, 0f, 1f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name + "_blur", node.Id, passV, 0, 1, 4, 1) },
            SamplerMode = EffectSamplerMode.LinearClamp,
            Inputs = new List<PassInputRef>
            {
                new() { ExternalKind = CompiledInputSourceKind.IntermediateSlot, ExternalSlot = -1, ProducerPassIndex = passH }
            },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        // Compose layout: p[0] = (sigma, 0, 0, 0), p[1] = shadowColor, p[2] = (dx, dy, shadowOnly, 0).
        int passCompose = logicalPasses.Count;
        var composeUniforms = new List<Vector4>
        {
            new(sigma, 0f, 0f, 0f),
            node.Color,
            new(dx, dy, node.Flag0 ? 1f : 0f, 0f)
        };
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DropShadowCompose_{node.Name}",
            WgslSource = BuildDropShadowComposeWgsl(),
            UniformFloats = PackUniformFloats(composeUniforms),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passCompose, 0, 3, 4, 12) },
            SamplerMode = EffectSamplerMode.LinearClamp,
            Inputs = new List<PassInputRef>
            {
                inputRef,
                new() { ExternalKind = CompiledInputSourceKind.IntermediateSlot, ExternalSlot = -1, ProducerPassIndex = passV }
            },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = passCompose;
    }

    private static void EmitConvolveMatrixPass(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var inputRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        var p = node.ParametersSpan;
        float gain = p.Length > 25 ? p[25] : 1f;
        float bias = p.Length > 26 ? p[26] : 0f;

        // Pack 25 floats into 7 vec4s (28 floats) + 1 control vec4.
        var vecs = new List<Vector4>(8);
        for (int g = 0; g < 7; g++)
        {
            int b = g * 4;
            vecs.Add(new Vector4(
                b + 0 < 25 ? p[b + 0] : 0f,
                b + 1 < 25 ? p[b + 1] : 0f,
                b + 2 < 25 ? p[b + 2] : 0f,
                b + 3 < 25 ? p[b + 3] : 0f));
        }

        vecs.Add(new Vector4(gain, bias, node.Flag0 ? 1f : 0f, 0f));

        int idx = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"Convolve5x5_{node.Name}",
            WgslSource = BuildConvolve5x5Wgsl(),
            UniformFloats = PackUniformFloats(vecs),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, idx, 0, vecs.Count, 4, vecs.Count * 4) },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef> { inputRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = idx;
    }

    private static void EmitDisplacementMapPass(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var contentRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        var mapRef = ResolveMaterializedInput(node.Inputs[1], byId, nodeToProducerPass);
        var p = node.ParametersSpan;
        float sx = p.Length > 0 ? p[0] : 16f;
        float sy = p.Length > 1 ? p[1] : 16f;

        int idx = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DisplacementMap_{node.Name}",
            WgslSource = BuildDisplacementMapWgsl(),
            UniformFloats = PackUniformFloats(new List<Vector4> { new(sx, sy, 0f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, idx, 0, 1, 4, 4) },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef> { contentRef, mapRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = idx;
    }

    private static void EmitLiquidGlassPass(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var backdropRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        var p = node.Parameters;
        float P(int index, float fallback) => index < p.Count ? p[index] : fallback;

        var vecs = new List<Vector4>
        {
            node.Color,                                                                  // p[0]: tint_color
            node.SecondaryColor,                                                         // p[1]: fallback_color
            new(P(0, 20f), P(1, 20f), P(2, 20f), P(3, 20f)),                             // p[2]: corner_radii
            new(P(4, 0.65f), P(5, 0.22f), P(6, 0.85f), P(7, 0.9f)),                      // p[3]: optics (refract, disp, fresnel, spec)
            new(P(8, -1.1f), P(9, 1.25f), P(10, 18f), P(11, (float)(int)node.GlassShapeKind)), // p[4]: surface
            new(P(12, node.Flag0 ? 1f : 0f), P(13, node.Flag1 ? 1f : 0f), P(14, 0f), P(15, 0f)), // p[5]: accessibility
            new(P(16, 0f), P(17, 0f), P(18, 0f), P(19, 0f)),                             // p[6]: secondary0
            new(P(20, 0f), P(21, 0f), P(22, 0f), P(23, 0f)),                             // p[7]: secondary1
            new(P(24, 0f), P(25, 0f), P(26, 0f), P(27, 0f)),                             // p[8]: secondary2
            new(P(28, 14f), P(29, 1f), P(30, 18f), P(31, 1.45f))                         // p[9]: extra (sec_r, opacity, rim_px, ior)
        };

        int idx = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"LiquidGlass_{node.Name}",
            WgslSource = BuildLiquidGlassWgsl(),
            UniformFloats = PackUniformFloats(vecs),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, idx, 0, vecs.Count, 4, vecs.Count * 4) },
            SamplerMode = node.SamplerMode,
            Inputs = new List<PassInputRef> { backdropRef },
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = idx;
    }

    private static void EmitTransitionPass(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var fromRef = ResolveMaterializedInput(node.Inputs[0], byId, nodeToProducerPass);
        var toRef = ResolveMaterializedInput(node.Inputs[1], byId, nodeToProducerPass);
        var passInputs = new List<PassInputRef> { fromRef, toRef };
        bool hasMask = node.Inputs.Count >= 3;
        if (hasMask)
        {
            passInputs.Add(ResolveMaterializedInput(node.Inputs[2], byId, nodeToProducerPass));
        }

        var p = node.ParametersSpan;
        float progress = p.Length > 0 ? p[0] : 0f;
        float smoothness = p.Length > 1 ? p[1] : 0.08f;
        float angle = p.Length > 2 ? p[2] : 0f;
        float blurStrength = p.Length > 3 ? p[3] : 12f;
        float stochastic = p.Length > 4 ? p[4] : (node.Flag0 ? 1f : 0f);

        var vecs = new List<Vector4>
        {
            new((float)(int)node.TransitionKind, progress, smoothness, angle),
            new(blurStrength, stochastic, hasMask ? 1f : 0f, 0f)
        };

        int idx = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"Transition_{node.TransitionKind}_{node.Name}",
            WgslSource = BuildTransitionWgsl(node.TransitionKind, hasMask, node.CustomCode),
            UniformFloats = PackUniformFloats(vecs),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, idx, 0, vecs.Count, 4, vecs.Count * 4) },
            SamplerMode = node.SamplerMode,
            Inputs = passInputs,
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = idx;
    }

    private static void EmitCustomWgslPass(
        EffectNode node,
        Dictionary<int, EffectNode> byId,
        Dictionary<int, int> nodeToProducerPass,
        Dictionary<int, int> nodeHalo,
        EffectPixelFormat targetFormat,
        List<LogicalPass> logicalPasses)
    {
        var passInputs = new List<PassInputRef>(node.Inputs.Count);
        for (int i = 0; i < node.Inputs.Count; i++)
        {
            passInputs.Add(ResolveMaterializedInput(node.Inputs[i], byId, nodeToProducerPass));
        }

        var p = node.ParametersSpan;
        int vecCount = Math.Max(1, (p.Length + 3) / 4);
        var vecs = new List<Vector4>(vecCount);
        for (int v = 0; v < vecCount; v++)
        {
            int b = v * 4;
            vecs.Add(new Vector4(
                b + 0 < p.Length ? p[b + 0] : 0f,
                b + 1 < p.Length ? p[b + 1] : 0f,
                b + 2 < p.Length ? p[b + 2] : 0f,
                b + 3 < p.Length ? p[b + 3] : 0f));
        }

        string wgsl;
        if (node.Flag0)
        {
            wgsl = node.CustomCode!;
        }
        else
        {
            var sb = new StringBuilder();
            EmitStandardHeader(sb, vecCount, passInputs.Count);
            sb.AppendLine(node.CustomCode);
            string customWrapper = GetPassTemplate("PASS_CUSTOM_WGSL_WRAPPER")
                .Replace("fn fs_custom_wgsl(", "fn fs_main(", StringComparison.Ordinal)
                .Replace("    // @slot:CUSTOM_WGSL_RETURN\n    return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);", "    return effect_main(uv);", StringComparison.Ordinal);
            sb.AppendLine(customWrapper);
            wgsl = sb.ToString();
        }

        int idx = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"CustomWgslPass_{node.Name}",
            WgslSource = wgsl,
            UniformFloats = PackUniformFloats(vecs),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, idx, 0, vecCount, 4, vecCount * 4) },
            SamplerMode = node.SamplerMode,
            Inputs = passInputs,
            DownsampleShift = 0,
            HaloPixels = nodeHalo[node.Id],
            TargetFormat = targetFormat,
            FusedNodeIds = new List<int> { node.Id }
        });

        nodeToProducerPass[node.Id] = idx;
    }

    // =========================================================================
    // Pooled Texture Lifetime Planner (Interval Graph Coloring)
    // =========================================================================

    private static int AssignPooledIntermediateSlots(List<LogicalPass> passes)
    {
        if (passes.Count == 0)
        {
            return 0;
        }

        int finalIndex = passes.Count - 1;
        passes[finalIndex].WritesFinalOutput = true;
        passes[finalIndex].AssignedSlot = -1;

        // Compute last consumer pass index for each pass's output.
        var lastUse = new int[passes.Count];
        Array.Fill(lastUse, -1);

        for (int p = 0; p < passes.Count; p++)
        {
            foreach (var input in passes[p].Inputs)
            {
                if (input.ProducerPassIndex >= 0 && p > lastUse[input.ProducerPassIndex])
                {
                    lastUse[input.ProducerPassIndex] = p;
                }
            }
        }

        // Track slot metadata: (shift, format, lastUsePass)
        var slotShifts = new List<int>();
        var slotFormats = new List<EffectPixelFormat>();
        var slotFreeAfter = new List<int>();

        for (int p = 0; p < finalIndex; p++)
        {
            var pass = passes[p];
            int chosen = -1;

            // Collect slots currently being read by pass p (must never alias input & output!).
            for (int s = 0; s < slotShifts.Count; s++)
            {
                if (slotShifts[s] != pass.DownsampleShift || slotFormats[s] != pass.TargetFormat)
                {
                    continue;
                }

                // Strictly < p ensures slot s is not read by pass p itself!
                if (slotFreeAfter[s] < p)
                {
                    chosen = s;
                    break;
                }
            }

            int lifetimeEnd = Math.Max(lastUse[p], p);
            if (chosen < 0)
            {
                chosen = slotShifts.Count;
                slotShifts.Add(pass.DownsampleShift);
                slotFormats.Add(pass.TargetFormat);
                slotFreeAfter.Add(lifetimeEnd);
            }
            else
            {
                slotFreeAfter[chosen] = lifetimeEnd;
            }

            pass.AssignedSlot = chosen;
        }

        return slotShifts.Count;
    }

    // =========================================================================
    // Canonical Structural Hash (Independent of Dynamic Uniform Values!)
    // =========================================================================

    private static (string CacheKey, ulong StructuralHash) ComputeStructuralKeyCore(
        EffectGraphDefinition graph,
        Dictionary<int, EffectNode> byId,
        List<int> topo)
    {
        var topoIndex = new Dictionary<int, int>(topo.Count);
        for (int i = 0; i < topo.Count; i++)
        {
            topoIndex[topo[i]] = i;
        }

        var sb = new StringBuilder(512);
        sb.Append("EGv2|fmt=").Append((int)graph.OutputFormat)
            .Append("|nodes=");

        for (int i = 0; i < topo.Count; i++)
        {
            var n = byId[topo[i]];
            int customPassVecCount = n.Kind == EffectNodeKind.CustomWgslPass
                ? Math.Max(1, (n.Parameters.Count + 3) / 4)
                : 0;
            sb.Append('(')
                .Append((int)n.Kind).Append(',')
                .Append(n.ImageSlot).Append(',')
                .Append((int)n.SamplerMode).Append(',')
                .Append((int)n.YuvColorSpace).Append(',')
                .Append((int)n.TransferFunction).Append(',')
                .Append(n.YuvFullRange ? '1' : '0').Append(',')
                .Append((int)n.BlendMode).Append(',')
                .Append((int)n.TransitionKind).Append(',')
                .Append((int)n.GlassShapeKind).Append(',')
                .Append(n.Kind == EffectNodeKind.DualKawaseBlur ? n.BlurIterations : 0).Append(',')
                .Append(n.ExtraTextureCount).Append(',')
                .Append(customPassVecCount).Append(',')
                // Structural boolean flags only (exclude dynamic runtime flags like LiquidGlass reduceTransparency/highContrast).
                .Append(n.Kind is EffectNodeKind.ColorMatrix or EffectNodeKind.ArithmeticComposite or EffectNodeKind.AlphaMask or EffectNodeKind.ConvolveMatrix or EffectNodeKind.DropShadow or EffectNodeKind.CustomWgslPass or EffectNodeKind.PqTonemap or EffectNodeKind.PlanarYuv
                    ? (n.Flag0 ? '1' : '0')
                    : '0')
                .Append(",in=[");
            for (int k = 0; k < n.Inputs.Count; k++)
            {
                if (k > 0) sb.Append(',');
                sb.Append(topoIndex[n.Inputs[k]]);
            }

            sb.Append(']');
            if (!string.IsNullOrEmpty(n.CustomCode))
            {
                sb.Append(",code=").Append(n.CustomCode.Length).Append(':').Append(n.CustomCode);
            }

            sb.Append(')');
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        byte[] sha256 = SHA256.HashData(utf8);
        string hexKey = Convert.ToHexString(sha256).ToLowerInvariant();

        // FNV-1a 64-bit hash of structural signature.
        ulong fnv = 14695981039346656037UL;
        for (int i = 0; i < utf8.Length; i++)
        {
            fnv ^= utf8[i];
            fnv *= 1099511628211UL;
        }

        return (hexKey, fnv);
    }

    // =========================================================================
    // Embedded WGSL Template Loader
    // =========================================================================

    private static readonly Lazy<IReadOnlyDictionary<string, string>> CommonTemplates =
        new(() => LoadEmbeddedSections("ProGPU.Transpiler.Shaders.EffectGraphCommon.wgsl"));

    private static readonly Lazy<IReadOnlyDictionary<string, string>> PassTemplates =
        new(() => LoadEmbeddedSections("ProGPU.Transpiler.Shaders.EffectGraphPasses.wgsl"));

    private static IReadOnlyDictionary<string, string> LoadEmbeddedSections(string resourceName)
    {
        var assembly = typeof(EffectGraphCompiler).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded shader resource '{resourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string raw = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);

        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        string? currentSection = null;
        var currentBody = new StringBuilder();

        string[] lines = raw.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            const string startMarker = "// @section:";
            const string endMarker = "// @endsection:";

            if (line.StartsWith(startMarker, StringComparison.Ordinal))
            {
                currentSection = line[startMarker.Length..].Trim();
                currentBody.Clear();
                continue;
            }

            if (line.StartsWith(endMarker, StringComparison.Ordinal))
            {
                if (currentSection is not null)
                {
                    sections[currentSection] = currentBody.ToString().TrimEnd('\n');
                    currentSection = null;
                    currentBody.Clear();
                }

                continue;
            }

            if (currentSection is not null)
            {
                if (currentBody.Length > 0)
                {
                    currentBody.Append('\n');
                }

                currentBody.Append(line);
            }
        }

        return sections;
    }

    private static string GetCommonTemplate(string section)
    {
        if (CommonTemplates.Value.TryGetValue(section, out string? value))
        {
            return value;
        }

        throw new InvalidOperationException($"Missing WGSL helper template section '{section}'.");
    }

    private static string GetPassTemplate(string section)
    {
        if (PassTemplates.Value.TryGetValue(section, out string? value))
        {
            return value;
        }

        throw new InvalidOperationException($"Missing WGSL pass template section '{section}'.");
    }

    // =========================================================================
    // WGSL Header & Helper Generators
    // =========================================================================

    private static float[] PackUniformFloats(List<Vector4> vecs)
    {
        // Slot 0 is viewport (width, height, 1/width, 1/height); slots 1..N are node params.
        var result = new float[(1 + vecs.Count) * 4];
        for (int i = 0; i < vecs.Count; i++)
        {
            int o = (1 + i) * 4;
            result[o + 0] = vecs[i].X;
            result[o + 1] = vecs[i].Y;
            result[o + 2] = vecs[i].Z;
            result[o + 3] = vecs[i].W;
        }

        return result;
    }

    private static void EmitStandardHeader(StringBuilder sb, int paramVec4Count, int textureCount)
    {
        int safeParams = Math.Max(paramVec4Count, 1);
        int safeTextures = Math.Clamp(textureCount, 1, EffectGraphLimits.MaxPassInputs);

        string uniformStruct = GetPassTemplate("HEADER_UNIFORM_STRUCT")
            .Replace("array<vec4<f32>, 10>", $"array<vec4<f32>, {safeParams}>", StringComparison.Ordinal);
        sb.AppendLine(uniformStruct);
        sb.AppendLine(GetPassTemplate("HEADER_BINDINGS_BASE"));

        string[] textureLines = GetPassTemplate("HEADER_TEXTURE_BINDINGS").Split('\n');
        for (int i = 0; i < safeTextures && i < textureLines.Length; i++)
        {
            sb.AppendLine(textureLines[i]);
        }

        sb.AppendLine();
        sb.AppendLine(GetPassTemplate("HEADER_VERTEX"));
        sb.AppendLine();
    }

    private static void EmitHelpers(StringBuilder sb, HashSet<string> needed, string? shaderToyWgsl)
    {
        if (needed.Contains("color_matrix"))
        {
            sb.AppendLine(GetCommonTemplate("color_matrix"));
        }

        if (needed.Contains("saturation"))
        {
            sb.AppendLine(GetCommonTemplate("saturation"));
        }

        if (needed.Contains("sepia"))
        {
            sb.AppendLine(GetCommonTemplate("sepia"));
        }

        if (needed.Contains("brightness_contrast"))
        {
            sb.AppendLine(GetCommonTemplate("brightness_contrast"));
        }

        if (needed.Contains("invert"))
        {
            sb.AppendLine(GetCommonTemplate("invert"));
        }

        if (needed.Contains("linear_transfer"))
        {
            sb.AppendLine(GetCommonTemplate("linear_transfer"));
        }

        if (needed.Contains("noise") || needed.Contains("blend"))
        {
            sb.AppendLine(GetCommonTemplate("noise"));
        }

        if (needed.Contains("blend"))
        {
            sb.AppendLine(GetCommonTemplate("blend"));
        }

        if (needed.Contains("yuv"))
        {
            sb.AppendLine(GetCommonTemplate("yuv"));
        }

        if (needed.Contains("pq"))
        {
            sb.AppendLine(GetCommonTemplate("pq"));
        }

        if (needed.Contains("lighting"))
        {
            sb.AppendLine(GetCommonTemplate("lighting"));
        }

        if (needed.Contains("rounded_rect"))
        {
            sb.AppendLine(GetCommonTemplate("rounded_rect"));
        }

        if (needed.Contains("shadertoy") && !string.IsNullOrWhiteSpace(shaderToyWgsl))
        {
            sb.AppendLine(GetCommonTemplate("shadertoy"));
            sb.AppendLine(shaderToyWgsl);
            sb.AppendLine();
        }
    }

    // =========================================================================
    // Spatial Pass WGSL Builders (Embedded Resource Templates)
    // =========================================================================

    private static string BuildSeparableGaussianWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine(GetPassTemplate("PASS_GAUSSIAN")
            .Replace("fn fs_gaussian(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildDualKawaseWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine(GetPassTemplate("PASS_DUAL_KAWASE")
            .Replace("fn fs_dual_kawase(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildSeparableBoxBlurWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine(GetPassTemplate("PASS_BOX_BLUR")
            .Replace("fn fs_box_blur(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildDropShadowComposeWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 3, 2);
        sb.AppendLine(GetPassTemplate("PASS_DROP_SHADOW_COMPOSE")
            .Replace("fn fs_drop_shadow_compose(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildConvolve5x5Wgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 8, 1);
        sb.AppendLine(GetPassTemplate("PASS_CONVOLVE_5X5")
            .Replace("fn fs_convolve_5x5(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildDisplacementMapWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 2);
        sb.AppendLine(GetPassTemplate("PASS_DISPLACEMENT_MAP")
            .Replace("fn fs_displacement_map(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildLiquidGlassWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 10, 1);
        sb.AppendLine(GetPassTemplate("PASS_LIQUID_GLASS")
            .Replace("fn fs_liquid_glass(", "fn fs_main(", StringComparison.Ordinal));
        return sb.ToString();
    }

    private static string BuildTransitionWgsl(EffectTransitionKind kind, bool hasMask, string? customWgsl)
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 2, hasMask ? 3 : 2);
        if (kind == EffectTransitionKind.CustomWgsl && !string.IsNullOrWhiteSpace(customWgsl))
        {
            sb.AppendLine(customWgsl);
            string customPass = GetPassTemplate("PASS_TRANSITION_CUSTOM_WRAPPER")
                .Replace("fn fs_transition_custom(", "fn fs_main(", StringComparison.Ordinal)
                .Replace(
                    "    // @slot:TRANSITION_CUSTOM_RETURN\n    return mix(from_c, to_c, clamp(u_pass.p[0].y, 0.0, 1.0));",
                    "    return transition_main(uv, from_c, to_c, clamp(u_pass.p[0].y, 0.0, 1.0));",
                    StringComparison.Ordinal);
            sb.AppendLine(customPass);
            return sb.ToString();
        }

        sb.AppendLine(GetPassTemplate("PASS_TRANSITION_HELPERS"));
        if (hasMask)
        {
            sb.AppendLine(GetPassTemplate("PASS_TRANSITION_WITH_MASK")
                .Replace("fn fs_transition_with_mask(", "fn fs_main(", StringComparison.Ordinal));
        }
        else
        {
            sb.AppendLine(GetPassTemplate("PASS_TRANSITION_NO_MASK")
                .Replace("fn fs_transition_no_mask(", "fn fs_main(", StringComparison.Ordinal));
        }

        return sb.ToString();
    }

    // =========================================================================
    // Scene Compositor WpfShaderEffect Adapter
    // =========================================================================

    private static readonly Regex SampleLevelRegex = new(
        @"textureSampleLevel\s*\(\s*u_tex(\d+)\s*,\s*u_sampler\s*,",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SampleRegex = new(
        @"textureSample\s*\(\s*u_tex(\d+)\s*,\s*u_sampler\s*,",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TextureIdentRegex = new(
        @"\bu_tex(\d+)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SamplerIdentRegex = new(
        @"\bu_sampler\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Builds a minimal <c>wpf_effect_main</c> WGSL module that samples the specified sampler register
    /// (used to present an offscreen multi-pass effect graph output through an owned shader effect).
    /// </summary>
    public static string BuildWpfRegisterSampleSource(int registerIndex)
    {
        if (registerIndex < 0 || registerIndex >= 16)
        {
            throw new ArgumentOutOfRangeException(nameof(registerIndex), "Sampler register index must be in [0, 15].");
        }

        return GetCommonTemplate("wpf_effect_main_header").Replace(
            "    return inputColor;",
            $"    return wpf_sample_register({registerIndex}u, uv_in);",
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Adapts a compiled <see cref="CompiledEffectPass"/> standalone WGSL module into a
    /// <c>wpf_effect_main(uv_in, inputColor)</c> fragment function compatible with
    /// <c>ProGPU.Scene</c>'s <c>WpfShaderEffectExtensionPipeline</c>.
    /// Preserves all helper functions, uniforms (<c>u_pass.viewport</c> -> <c>effect.constants[0]</c>,
    /// <c>u_pass.p[i]</c> -> <c>effect.constants[1 + i]</c>), and multi-texture bindings
    /// (<c>u_tex{k}</c> -> <c>sourceTexture{k}</c>, <c>sourceSampler{k}</c>).
    /// </summary>
    public static string BuildWpfShaderEffectSource(CompiledEffectPass pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        string src = pass.WgslSource.Replace("\r\n", "\n", StringComparison.Ordinal);

        int fsFnIndex = src.IndexOf("fn fs_main(", StringComparison.Ordinal);
        if (fsFnIndex < 0)
        {
            throw new InvalidOperationException($"Compiled pass '{pass.Label}' does not contain a standard fs_main entry point.");
        }

        // Locate the start of the fragment stage attribute line immediately preceding fn fs_main.
        int fsHeaderStart = fsFnIndex;
        int prevLineEnd = src.LastIndexOf('\n', Math.Max(0, fsFnIndex - 1));
        if (prevLineEnd >= 0)
        {
            int prevLineStart = prevLineEnd > 0 ? src.LastIndexOf('\n', prevLineEnd - 1) + 1 : 0;
            string prevLine = src[prevLineStart..prevLineEnd].Trim();
            if (prevLine.StartsWith('@'))
            {
                fsHeaderStart = prevLineStart;
            }
        }

        // Locate the end of vs_main so helper functions declared between vs_main and fs_main are preserved.
        int helpersStart = 0;
        int vsFnIndex = src.IndexOf("fn vs_main(", StringComparison.Ordinal);
        if (vsFnIndex >= 0 && vsFnIndex < fsHeaderStart)
        {
            int vsOpen = src.IndexOf('{', vsFnIndex);
            int vsClose = vsOpen >= 0 ? FindMatchingBrace(src, vsOpen) : -1;
            if (vsClose >= 0 && vsClose < fsHeaderStart)
            {
                helpersStart = vsClose + 1;
            }
        }

        int fsOpen = src.IndexOf('{', fsFnIndex);
        int fsClose = fsOpen >= 0 ? FindMatchingBrace(src, fsOpen) : -1;
        if (fsOpen < 0 || fsClose < 0)
        {
            throw new InvalidOperationException($"Compiled pass '{pass.Label}' has an unterminated fs_main body.");
        }

        string helpersRaw = src[helpersStart..fsHeaderStart].Trim();
        string fsBodyRaw = src[(fsOpen + 1)..fsClose].Trim('\n', '\r');

        string helpersAdapted = RewritePassIdentifiersForWpf(helpersRaw);
        string fsBodyAdapted = RewritePassIdentifiersForWpf(fsBodyRaw);

        string entryWrapped = GetCommonTemplate("wpf_effect_main_header").Replace(
            "    return inputColor;",
            fsBodyAdapted,
            StringComparison.Ordinal);

        if (string.IsNullOrEmpty(helpersAdapted))
        {
            return entryWrapped;
        }

        return helpersAdapted + "\n\n" + entryWrapped;
    }

    private static int FindMatchingBrace(string text, int openBraceIndex)
    {
        int depth = 0;
        for (int i = openBraceIndex; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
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

    private static string RewritePassIdentifiersForWpf(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return string.Empty;
        }

        string result = SampleLevelRegex.Replace(code, "textureSampleLevel(sourceTexture$1, sourceSampler$1,");
        result = SampleRegex.Replace(result, "textureSample(sourceTexture$1, sourceSampler$1,");
        result = TextureIdentRegex.Replace(result, "sourceTexture$1");
        result = SamplerIdentRegex.Replace(result, "sourceSampler0");
        result = result.Replace("u_pass.viewport", "effect.constants[0]", StringComparison.Ordinal);
        result = RewriteUniformParamAccesses(result);
        result = result.Replace("in.position.xy", "(uv_in * max(effect.constants[0].xy, vec2<f32>(1.0)))", StringComparison.Ordinal);
        result = result.Replace("in.uv", "uv_in", StringComparison.Ordinal);
        return result;
    }

    private static string RewriteUniformParamAccesses(string code)
    {
        const string token = "u_pass.p[";
        int searchFrom = 0;
        int idx = code.IndexOf(token, searchFrom, StringComparison.Ordinal);
        if (idx < 0)
        {
            return code;
        }

        var sb = new StringBuilder(code.Length + 64);
        while (idx >= 0)
        {
            sb.Append(code, searchFrom, idx - searchFrom);
            int exprStart = idx + token.Length;
            int depth = 1;
            int pos = exprStart;
            while (pos < code.Length && depth > 0)
            {
                if (code[pos] == '[') depth++;
                else if (code[pos] == ']') depth--;
                pos++;
            }

            if (depth != 0)
            {
                sb.Append(code, idx, code.Length - idx);
                return sb.ToString();
            }

            string innerExpr = code[exprStart..(pos - 1)].Trim();
            sb.Append("effect.constants[1 + (").Append(innerExpr).Append(")]");
            searchFrom = pos;
            idx = code.IndexOf(token, searchFrom, StringComparison.Ordinal);
        }

        sb.Append(code, searchFrom, code.Length - searchFrom);
        return sb.ToString();
    }
}
