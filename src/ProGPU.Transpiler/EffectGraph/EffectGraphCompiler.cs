using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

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
        if (passUniformBuffers.Length != Passes.Count || floatOffsetWithinNode < 0)
        {
            return false;
        }

        bool updated = false;
        for (int p = 0; p < Passes.Count; p++)
        {
            var pass = Passes[p];
            for (int b = 0; b < pass.UniformBindings.Count; b++)
            {
                var binding = pass.UniformBindings[b];
                if (binding.NodeId != nodeId)
                {
                    continue;
                }

                int destOffset = binding.FloatOffset + floatOffsetWithinNode;
                int available = binding.FloatCount - floatOffsetWithinNode;
                if (available <= 0 || destOffset + values.Length > passUniformBuffers[p].Length)
                {
                    return false;
                }

                int count = Math.Min(values.Length, available);
                for (int i = 0; i < count; i++)
                {
                    if (!float.IsFinite(values[i]))
                    {
                        return false;
                    }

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
        (string cacheKey, ulong structuralHash) = ComputeStructuralCacheKey(graph, byId, topo, logicalPasses, slotCount);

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
                        body.AppendLine($"    let rgb_{id}: vec3<f32> = eg_ycbcr_to_rgb(y_raw_{id}, uv_raw_{id}.x, uv_raw_{id}.y, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].z + 0.5));");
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
                    body.AppendLine($"    let sat_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let sat_l_{id}: f32 = dot(sat_in_{id}.rgb, vec3<f32>(0.2126, 0.7152, 0.0722));");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(clamp(mix(vec3<f32>(sat_l_{id}), sat_in_{id}.rgb, max(u_pass.p[{u}].x, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0)), sat_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.Sepia:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float amt = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(amt, 0f, 0f, 0f) });
                    body.AppendLine($"    let sep_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let sep_c_{id}: vec3<f32> = vec3<f32>(dot(sep_in_{id}.rgb, vec3<f32>(0.393, 0.769, 0.189)), dot(sep_in_{id}.rgb, vec3<f32>(0.349, 0.686, 0.168)), dot(sep_in_{id}.rgb, vec3<f32>(0.272, 0.534, 0.131)));");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(clamp(mix(sep_in_{id}.rgb, sep_c_{id}, clamp(u_pass.p[{u}].x, 0.0, 1.0)), vec3<f32>(0.0), vec3<f32>(1.0)), sep_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.BrightnessContrast:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float br = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 0f;
                    float ct = n.ParametersSpan.Length > 1 ? n.ParametersSpan[1] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(br, ct, 0f, 0f) });
                    body.AppendLine($"    let bc_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let bc_rgb_{id}: vec3<f32> = clamp((bc_in_{id}.rgb + vec3<f32>(u_pass.p[{u}].x) - vec3<f32>(0.5)) * u_pass.p[{u}].y + vec3<f32>(0.5), vec3<f32>(0.0), vec3<f32>(1.0));");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(bc_rgb_{id}, bc_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.Invert:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    float amt = n.ParametersSpan.Length > 0 ? n.ParametersSpan[0] : 1f;
                    int u = AllocUniformVec4s(n, new[] { new Vector4(amt, 0f, 0f, 0f) });
                    body.AppendLine($"    let inv_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(mix(inv_in_{id}.rgb, vec3<f32>(1.0) - inv_in_{id}.rgb, clamp(u_pass.p[{u}].x, 0.0, 1.0)), inv_in_{id}.a);");
                    break;
                }

                case EffectNodeKind.LinearTransfer:
                {
                    string src = ResolveInputExpr(n.Inputs[0]);
                    int u = AllocUniformVec4s(n, new[] { n.Color, n.SecondaryColor });
                    body.AppendLine($"    let v_{id}: vec4<f32> = clamp({src} * u_pass.p[{u}] + u_pass.p[{u + 1}], vec4<f32>(0.0), vec4<f32>(1.0));");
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
                    int u = AllocUniformVec4s(n, new[] { new Vector4((float)(int)n.YuvColorSpace, n.YuvFullRange ? 1f : 0f, 0f, 0f) });
                    helpersNeeded.Add("yuv");
                    body.AppendLine($"    let yuv_in_{id}: vec4<f32> = {src};");
                    body.AppendLine($"    let v_{id}: vec4<f32> = vec4<f32>(eg_ycbcr_to_rgb(yuv_in_{id}.r, yuv_in_{id}.g, yuv_in_{id}.b, u32(u_pass.p[{u}].x + 0.5), u32(u_pass.p[{u}].y + 0.5)), yuv_in_{id}.a);");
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
        wgsl.AppendLine("@fragment");
        wgsl.AppendLine("fn fs_main(in: VsOut) -> @location(0) vec4<f32> {");
        wgsl.AppendLine("    let uv: vec2<f32> = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));");
        wgsl.AppendLine("    let dims: vec2<f32> = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));");
        wgsl.AppendLine("    let frag_pos: vec2<f32> = in.position.xy;");
        wgsl.Append(body);
        wgsl.AppendLine($"    return v_{rootNode.Id};");
        wgsl.AppendLine("}");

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
                new(node.Name, node.Id, passH, 0, 1, 4, 4)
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
                new(node.Name, node.Id, passV, 0, 1, 4, 4)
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
                    new(node.Name, node.Id, idx, 0, 1, 4, 4)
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
                    new(node.Name, node.Id, idx, 0, 1, 4, 4)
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
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passH, 0, 1, 4, 4) },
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
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passV, 0, 1, 4, 4) },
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

        int passH = logicalPasses.Count;
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DropShadowBlurH_{node.Name}",
            WgslSource = blurWgsl,
            UniformFloats = PackUniformFloats(new List<Vector4> { new(sigma, 1f, 0f, 0f) }),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name + "_blur", node.Id, passH, 0, 1, 4, 4) },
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
            UniformBindings = new List<EffectUniformBinding> { new(node.Name + "_blur", node.Id, passV, 0, 1, 4, 4) },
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

        int passCompose = logicalPasses.Count;
        var composeUniforms = new List<Vector4>
        {
            node.Color,
            new(dx, dy, node.Flag0 ? 1f : 0f, 0f)
        };
        logicalPasses.Add(new LogicalPass
        {
            Label = $"DropShadowCompose_{node.Name}",
            WgslSource = BuildDropShadowComposeWgsl(),
            UniformFloats = PackUniformFloats(composeUniforms),
            UniformBindings = new List<EffectUniformBinding> { new(node.Name, node.Id, passCompose, 0, 2, 4, 8) },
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
            sb.AppendLine("@fragment");
            sb.AppendLine("fn fs_main(in: VsOut) -> @location(0) vec4<f32> {");
            sb.AppendLine("    return effect_main(clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0)));");
            sb.AppendLine("}");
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

    private static (string CacheKey, ulong StructuralHash) ComputeStructuralCacheKey(
        EffectGraphDefinition graph,
        Dictionary<int, EffectNode> byId,
        List<int> topo,
        List<LogicalPass> passes,
        int slotCount)
    {
        var sb = new StringBuilder(512);
        sb.Append("EGv1|fmt=").Append((int)graph.OutputFormat)
            .Append("|slots=").Append(slotCount)
            .Append("|passes=").Append(passes.Count)
            .Append("|nodes=");

        foreach (int id in topo)
        {
            var n = byId[id];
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
                // Structural boolean flags only (exclude dynamic runtime flags like LiquidGlass reduceTransparency/highContrast)
                .Append(n.Kind is EffectNodeKind.ColorMatrix or EffectNodeKind.ArithmeticComposite or EffectNodeKind.AlphaMask or EffectNodeKind.ConvolveMatrix or EffectNodeKind.DropShadow or EffectNodeKind.CustomWgslPass or EffectNodeKind.PqTonemap or EffectNodeKind.PlanarYuv
                    ? (n.Flag0 ? '1' : '0')
                    : '0')
                .Append(",in=[");
            for (int k = 0; k < n.Inputs.Count; k++)
            {
                if (k > 0) sb.Append(',');
                sb.Append(topo.IndexOf(n.Inputs[k]));
            }

            sb.Append(']');
            if (!string.IsNullOrEmpty(n.CustomCode))
            {
                sb.Append(",code=").Append(n.CustomCode.Length).Append(':').Append(n.CustomCode);
            }

            sb.Append(')');
        }

        sb.Append("|plan=");
        for (int i = 0; i < passes.Count; i++)
        {
            var lp = passes[i];
            sb.Append('[')
                .Append(lp.AssignedSlot).Append(',')
                .Append(lp.DownsampleShift).Append(',')
                .Append((int)lp.SamplerMode).Append(',')
                .Append((int)lp.TargetFormat).Append(',')
                .Append(lp.UniformFloats.Length).Append(',');
            for (int k = 0; k < lp.Inputs.Count; k++)
            {
                var inp = lp.Inputs[k];
                sb.Append((int)inp.ExternalKind).Append(':').Append(inp.ProducerPassIndex >= 0 ? passes[inp.ProducerPassIndex].AssignedSlot : inp.ExternalSlot).Append(';');
            }

            sb.Append(']');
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

        sb.AppendLine("struct PassUniforms {");
        sb.AppendLine("    viewport: vec4<f32>,");
        sb.AppendLine($"    p: array<vec4<f32>, {safeParams}>,");
        sb.AppendLine("};");
        sb.AppendLine("@group(0) @binding(0) var<uniform> u_pass: PassUniforms;");
        sb.AppendLine("@group(0) @binding(1) var u_sampler: sampler;");
        for (int i = 0; i < safeTextures; i++)
        {
            sb.AppendLine($"@group(0) @binding({2 + i}) var u_tex{i}: texture_2d<f32>;");
        }

        sb.AppendLine();
        sb.AppendLine("struct VsOut {");
        sb.AppendLine("    @builtin(position) position: vec4<f32>,");
        sb.AppendLine("    @location(0) uv: vec2<f32>,");
        sb.AppendLine("};");
        sb.AppendLine();
        sb.AppendLine("@vertex");
        sb.AppendLine("fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {");
        sb.AppendLine("    let x = select(-1.0, 3.0, vid == 1u);");
        sb.AppendLine("    let y = select(-1.0, 3.0, vid == 2u);");
        sb.AppendLine("    var out: VsOut;");
        sb.AppendLine("    out.position = vec4<f32>(x, y, 0.0, 1.0);");
        sb.AppendLine("    out.uv = vec2<f32>(0.5 * x + 0.5, 0.5 - 0.5 * y);");
        sb.AppendLine("    return out;");
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitHelpers(StringBuilder sb, HashSet<string> needed, string? shaderToyWgsl)
    {
        if (needed.Contains("color_matrix"))
        {
            sb.AppendLine("""
fn eg_color_matrix(c: vec4<f32>, r0: vec4<f32>, r1: vec4<f32>, r2: vec4<f32>, r3: vec4<f32>, off: vec4<f32>, premul_in: bool) -> vec4<f32> {
    var s = c;
    if (!premul_in && c.a > 0.00001) {
        s = vec4<f32>(c.rgb / c.a, c.a);
    }
    var out = s.r * r0 + s.g * r1 + s.b * r2 + s.a * r3 + off;
    out = clamp(out, vec4<f32>(0.0), vec4<f32>(1.0));
    if (!premul_in) {
        out = vec4<f32>(out.rgb * out.a, out.a);
    }
    return out;
}
""");
        }

        if (needed.Contains("noise") || needed.Contains("blend"))
        {
            sb.AppendLine("""
fn eg_hash_noise(pos: vec2<f32>) -> f32 {
    let v = dot(floor(pos), vec2<f32>(12.9898, 78.233));
    return fract(sin(v) * 43758.5453);
}
""");
        }

        if (needed.Contains("blend"))
        {
            sb.AppendLine("""
fn eg_lum(c: vec3<f32>) -> f32 {
    return dot(c, vec3<f32>(0.3, 0.59, 0.11));
}
fn eg_sat_val(c: vec3<f32>) -> f32 {
    return max(max(c.r, c.g), c.b) - min(min(c.r, c.g), c.b);
}
fn eg_clip_color(in_c: vec3<f32>) -> vec3<f32> {
    var c = in_c;
    let l = eg_lum(c);
    let n = min(min(c.r, c.g), c.b);
    let x = max(max(c.r, c.g), c.b);
    if (n < 0.0 && l > n) {
        c = vec3<f32>(l) + (c - vec3<f32>(l)) * l / (l - n);
    }
    if (x > 1.0 && x > l) {
        c = vec3<f32>(l) + (c - vec3<f32>(l)) * (1.0 - l) / (x - l);
    }
    return c;
}
fn eg_set_lum(c: vec3<f32>, l: f32) -> vec3<f32> {
    return eg_clip_color(c + vec3<f32>(l - eg_lum(c)));
}
fn eg_set_sat(in_c: vec3<f32>, s: f32) -> vec3<f32> {
    let cmin = min(min(in_c.r, in_c.g), in_c.b);
    let cmax = max(max(in_c.r, in_c.g), in_c.b);
    let span = cmax - cmin;
    if (span <= 0.00001) {
        return vec3<f32>(0.0);
    }
    return (in_c - vec3<f32>(cmin)) * (s / span);
}
fn eg_soft_light_ch(b: f32, s: f32) -> f32 {
    if (s <= 0.5) {
        return b - (1.0 - 2.0 * s) * b * (1.0 - b);
    }
    let d = select(sqrt(max(b, 0.0)), ((16.0 * b - 12.0) * b + 4.0) * b, b <= 0.25);
    return b + (2.0 * s - 1.0) * (d - b);
}
fn eg_dodge_ch(b: f32, s: f32) -> f32 {
    if (b <= 0.0) { return 0.0; }
    if (s >= 1.0) { return 1.0; }
    return min(1.0, b / max(1.0 - s, 0.00001));
}
fn eg_burn_ch(b: f32, s: f32) -> f32 {
    if (b >= 1.0) { return 1.0; }
    if (s <= 0.0) { return 0.0; }
    return 1.0 - min(1.0, (1.0 - b) / max(s, 0.00001));
}
fn eg_blend_ch(mode: u32, b: f32, s: f32) -> f32 {
    switch mode {
        case 1u { return b * s; }
        case 2u { return b + s - b * s; }
        case 3u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, b <= 0.5); }
        case 4u { return min(b, s); }
        case 5u { return max(b, s); }
        case 6u { return eg_dodge_ch(b, s); }
        case 7u { return eg_burn_ch(b, s); }
        case 8u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, s <= 0.5); }
        case 9u { return eg_soft_light_ch(b, s); }
        case 10u { return abs(b - s); }
        case 11u { return b + s - 2.0 * b * s; }
        case 16u { return max(b + s - 1.0, 0.0); }
        case 17u {
            if (s <= 0.5) { return eg_burn_ch(b, 2.0 * s); }
            return eg_dodge_ch(b, 2.0 * s - 1.0);
        }
        case 18u { return clamp(b + 2.0 * s - 1.0, 0.0, 1.0); }
        case 19u {
            if (s <= 0.5) { return min(b, 2.0 * s); }
            return max(b, 2.0 * s - 1.0);
        }
        case 20u { return select(0.0, 1.0, b + s >= 1.0); }
        case 23u { return max(b - s, 0.0); }
        case 24u {
            if (s <= 0.00001) { return select(1.0, 0.0, b <= 0.0); }
            return min(b / s, 1.0);
        }
        default { return s; }
    }
}
fn eg_blend(dst: vec4<f32>, src_in: vec4<f32>, mode: u32, opacity: f32, frag_pos: vec2<f32>) -> vec4<f32> {
    let sa = clamp(src_in.a * opacity, 0.0, 1.0);
    let da = clamp(dst.a, 0.0, 1.0);
    let s_rgb = select(vec3<f32>(0.0), clamp(src_in.rgb / max(src_in.a, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), src_in.a > 0.00001);
    let d_rgb = select(vec3<f32>(0.0), clamp(dst.rgb / max(da, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), da > 0.00001);
    if (mode == 25u) {
        if (sa > 0.0 && eg_hash_noise(frag_pos) < sa) {
            return vec4<f32>(s_rgb, 1.0);
        }
        return dst;
    }
    var mixed = s_rgb;
    if (mode == 12u) {
        mixed = eg_set_lum(eg_set_sat(s_rgb, eg_sat_val(d_rgb)), eg_lum(d_rgb));
    } else if (mode == 13u) {
        mixed = eg_set_lum(eg_set_sat(d_rgb, eg_sat_val(s_rgb)), eg_lum(d_rgb));
    } else if (mode == 14u) {
        mixed = eg_set_lum(s_rgb, eg_lum(d_rgb));
    } else if (mode == 15u) {
        mixed = eg_set_lum(d_rgb, eg_lum(s_rgb));
    } else if (mode == 21u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) < eg_lum(d_rgb));
    } else if (mode == 22u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) > eg_lum(d_rgb));
    } else if (mode != 0u) {
        mixed = vec3<f32>(eg_blend_ch(mode, d_rgb.r, s_rgb.r), eg_blend_ch(mode, d_rgb.g, s_rgb.g), eg_blend_ch(mode, d_rgb.b, s_rgb.b));
    }
    let out_a = sa + da - sa * da;
    let src_premul = s_rgb * sa;
    let out_rgb = src_premul * (1.0 - da) + dst.rgb * (1.0 - sa) + mixed * sa * da;
    return clamp(vec4<f32>(out_rgb, out_a), vec4<f32>(0.0), vec4<f32>(1.0));
}
""");
        }

        if (needed.Contains("yuv"))
        {
            sb.AppendLine("""
fn eg_ycbcr_to_rgb(y_raw: f32, cb_raw: f32, cr_raw: f32, matrix_id: u32, full_range: u32) -> vec3<f32> {
    let y_lim = (y_raw - (16.0 / 255.0)) * (255.0 / 219.0);
    let cb_lim = (cb_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let cr_lim = (cr_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let y = select(y_lim, y_raw, full_range == 1u);
    let cb = select(cb_lim, cb_raw - 0.5, full_range == 1u);
    let cr = select(cr_lim, cr_raw - 0.5, full_range == 1u);
    let rgb601 = vec3<f32>(y + 1.402 * cr, y - 0.344136 * cb - 0.714136 * cr, y + 1.772 * cb);
    let rgb709 = vec3<f32>(y + 1.5748 * cr, y - 0.187324 * cb - 0.468124 * cr, y + 1.8556 * cb);
    let rgb2020 = vec3<f32>(y + 1.4746 * cr, y - 0.164553 * cb - 0.571353 * cr, y + 1.8814 * cb);
    let m1 = select(rgb601, rgb709, matrix_id == 1u);
    return clamp(select(m1, rgb2020, matrix_id == 2u), vec3<f32>(0.0), vec3<f32>(1.0));
}
""");
        }

        if (needed.Contains("pq"))
        {
            sb.AppendLine("""
fn eg_pq_to_nits(pq: vec3<f32>) -> vec3<f32> {
    let v = clamp(pq, vec3<f32>(0.0), vec3<f32>(1.0));
    let vp = pow(v, vec3<f32>(1.0 / 78.84375));
    let num = max(vp - vec3<f32>(0.8359375), vec3<f32>(0.0));
    let den = max(vec3<f32>(18.8515625) - 18.6875 * vp, vec3<f32>(0.000001));
    return pow(num / den, vec3<f32>(1.0 / 0.1593017578125)) * 10000.0;
}
fn eg_linear_to_srgb(c: vec3<f32>) -> vec3<f32> {
    let cl = clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
    let low = cl * 12.92;
    let high = 1.055 * pow(cl, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return select(high, low, cl <= vec3<f32>(0.0031308));
}
fn eg_pq_tonemap(c: vec4<f32>, paper_white: f32, max_nits: f32, output_scrgb: bool) -> vec4<f32> {
    let nits = min(eg_pq_to_nits(c.rgb), vec3<f32>(max(max_nits, 80.0)));
    if (output_scrgb) {
        return vec4<f32>(nits / 80.0, c.a);
    }
    let norm = nits / max(paper_white, 80.0);
    let mapped = norm / (vec3<f32>(1.0) + norm);
    return vec4<f32>(eg_linear_to_srgb(mapped), c.a);
}
""");
        }

        if (needed.Contains("lighting"))
        {
            sb.AppendLine("""
fn eg_scene_lighting(c: vec4<f32>, light_color: vec3<f32>, light_dir: vec3<f32>, coeffs: vec4<f32>) -> vec4<f32> {
    let n = vec3<f32>(0.0, 0.0, 1.0);
    let l = normalize(select(vec3<f32>(0.0, 0.0, 1.0), light_dir, length(light_dir) > 0.0001));
    let h = normalize(l + vec3<f32>(0.0, 0.0, 1.0));
    let diff = max(dot(n, l), 0.0) * coeffs.y;
    let spec = pow(max(dot(n, h), 0.0), max(coeffs.w, 1.0)) * coeffs.z;
    let factor = vec3<f32>(coeffs.x) + light_color * (diff + spec);
    return vec4<f32>(clamp(c.rgb * factor, vec3<f32>(0.0), vec3<f32>(1.0)), c.a);
}
""");
        }

        if (needed.Contains("rounded_rect"))
        {
            sb.AppendLine("""
fn eg_rounded_rect_coverage(uv: vec2<f32>, dims: vec2<f32>, r4: vec4<f32>) -> f32 {
    let half_size = dims * 0.5;
    let p = uv * dims - half_size;
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = clamp(select(rx.x, rx.y, p.y > 0.0), 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(r);
    let d = min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - r;
    return clamp(0.5 - d, 0.0, 1.0);
}
""");
        }

        if (needed.Contains("shadertoy") && !string.IsNullOrWhiteSpace(shaderToyWgsl))
        {
            sb.AppendLine("""
struct ShaderToyInputs {
    iResolution: vec3<f32>,
    iTime: f32,
    iTimeDelta: f32,
    iFrame: i32,
    iFrameRate: f32,
    iMouse: vec4<f32>,
    iDate: vec4<f32>,
};
var<private> inputs: ShaderToyInputs;
""");
            sb.AppendLine(shaderToyWgsl);
            sb.AppendLine();
        }
    }

    // =========================================================================
    // Spatial Pass WGSL Builders (Strict, Valid, Uniformity-Safe WGSL)
    // =========================================================================

    private static string BuildSeparableGaussianWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let sigma = max(u_pass.p[0].x, 0.0);
    if (sigma <= 0.01) {
        return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    let radius = min(i32(ceil(sigma * 3.0)), 16);
    let inv_2sigma2 = 0.5 / max(sigma * sigma, 0.0001);
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var wsum = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) {
            break;
        }
        let fi = f32(i);
        let w = exp(-(fi * fi) * inv_2sigma2);
        let off = step_uv * fi;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        wsum += 2.0 * w;
    }
    return acc / wsum;
}
""");
        return sb.ToString();
    }

    private static string BuildDualKawaseWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let offset = max(u_pass.p[0].x, 0.5);
    let hp = (vec2<f32>(1.0) / dims) * offset;
    if (u_pass.p[0].y < 0.5) {
        var s = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 4.0;
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv - hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        return s * 0.125;
    }
    var s = textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, -hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    return s / 12.0;
}
""");
        return sb.ToString();
    }

    private static string BuildSeparableBoxBlurWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 1);
        sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let radius = min(i32(ceil(max(u_pass.p[0].x, 0.0))), 16);
    if (radius <= 0) {
        return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var count = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) {
            break;
        }
        let off = step_uv * f32(i);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        count += 2.0;
    }
    return acc / count;
}
""");
        return sb.ToString();
    }

    private static string BuildDropShadowComposeWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 2, 2);
        sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let shadow_uv = uv - u_pass.p[1].xy / dims;
    let in_bounds = all(shadow_uv >= vec2<f32>(0.0)) && all(shadow_uv <= vec2<f32>(1.0));
    let blurred = textureSampleLevel(u_tex1, u_sampler, clamp(shadow_uv, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let shadow_a = select(0.0, blurred.a * u_pass.p[0].a, in_bounds);
    let shadow = vec4<f32>(u_pass.p[0].rgb * shadow_a, shadow_a);
    if (u_pass.p[1].z > 0.5) {
        return shadow;
    }
    let src = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    return src + shadow * (1.0 - src.a);
}
""");
        return sb.ToString();
    }

    private static string BuildConvolve5x5Wgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 8, 1);
        sb.AppendLine("""
fn eg_kernel_val(idx: i32) -> f32 {
    let v = u_pass.p[idx / 4];
    let c = idx % 4;
    if (c == 0) { return v.x; }
    if (c == 1) { return v.y; }
    if (c == 2) { return v.z; }
    return v.w;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let texel = vec2<f32>(1.0) / dims;
    var acc = vec4<f32>(0.0);
    for (var row: i32 = -2; row <= 2; row = row + 1) {
        for (var col: i32 = -2; col <= 2; col = col + 1) {
            let k = eg_kernel_val((row + 2) * 5 + (col + 2));
            let s_uv = clamp(uv + vec2<f32>(f32(col), f32(row)) * texel, vec2<f32>(0.0), vec2<f32>(1.0));
            acc += textureSampleLevel(u_tex0, u_sampler, s_uv, 0.0) * k;
        }
    }
    let gain = u_pass.p[7].x;
    let bias = u_pass.p[7].y;
    let keep_alpha = u_pass.p[7].z > 0.5;
    let center = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let out_c = clamp(acc * gain + vec4<f32>(bias), vec4<f32>(0.0), vec4<f32>(1.0));
    return select(out_c, vec4<f32>(out_c.rgb, center.a), keep_alpha);
}
""");
        return sb.ToString();
    }

    private static string BuildDisplacementMapWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 1, 2);
        sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let disp = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    let delta = (disp.rg - vec2<f32>(0.5)) * u_pass.p[0].xy / dims;
    return textureSampleLevel(u_tex0, u_sampler, clamp(uv + delta, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
}
""");
        return sb.ToString();
    }

    private static string BuildLiquidGlassWgsl()
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 10, 1);
        sb.AppendLine("""
fn eg_smin_poly(a: f32, b: f32, k: f32) -> f32 {
    let kk = max(k, 0.001);
    let h = max(kk - abs(a - b), 0.0) / kk;
    return min(a, b) - h * h * kk * 0.25;
}
fn eg_sd_rounded_box(p: vec2<f32>, half_size: vec2<f32>, r4: vec4<f32>) -> f32 {
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = select(rx.x, rx.y, p.y > 0.0);
    let cr = clamp(r, 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(cr);
    return min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - cr;
}
fn eg_eval_glass_sdf(p_px: vec2<f32>, dims: vec2<f32>) -> f32 {
    let half_size = dims * 0.5;
    let centered = p_px - half_size;
    let shape_kind = u_pass.p[4].w;
    var radii = u_pass.p[2];
    if (shape_kind > 0.5 && shape_kind < 1.5) {
        radii = vec4<f32>(min(half_size.x, half_size.y));
    }
    var d = eg_sd_rounded_box(centered, half_size, radii);
    if (shape_kind >= 1.5) {
        let count = i32(clamp(u_pass.p[5].w + 0.5, 0.0, 3.0));
        let k = max(u_pass.p[4].z, 1.0);
        let sec_r = vec4<f32>(max(u_pass.p[9].x, 4.0));
        if (count >= 1) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[6].xy * dims, max(u_pass.p[6].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 2) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[7].xy * dims, max(u_pass.p[7].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 3) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[8].xy * dims, max(u_pass.p[8].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
    }
    return d;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let inv_dims = vec2<f32>(1.0) / dims;
    let p_px = in.uv * dims;
    let d = eg_eval_glass_sdf(p_px, dims);
    let coverage = clamp(0.5 - d, 0.0, 1.0);
    let opacity = clamp(select(1.0, u_pass.p[9].y, u_pass.p[9].y > 0.0), 0.0, 1.0);
    let reduce_t = clamp(u_pass.p[5].x, 0.0, 1.0);
    let contrast_t = clamp(u_pass.p[5].y, 0.0, 1.0);
    let dark_mode = clamp(u_pass.p[5].z, 0.0, 1.0);

    let gx = eg_eval_glass_sdf(p_px + vec2<f32>(1.0, 0.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(1.0, 0.0), dims);
    let gy = eg_eval_glass_sdf(p_px + vec2<f32>(0.0, 1.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(0.0, 1.0), dims);
    let grad = vec2<f32>(gx, gy);
    let normal2d = grad / max(length(grad), 0.0001);

    let rim_width = max(select(18.0, u_pass.p[9].z, u_pass.p[9].z > 0.5), 2.0);
    let dist_inside = max(-d, 0.0);
    let rim_u = clamp(1.0 - dist_inside / rim_width, 0.0, 1.0);
    let bevel = rim_u * rim_u * (3.0 - 2.0 * rim_u);
    let normal3d = normalize(vec3<f32>(normal2d * bevel, sqrt(max(1.0 - bevel * bevel, 0.05))));

    let ior = clamp(select(1.45, u_pass.p[9].w, u_pass.p[9].w > 1.0), 1.01, 2.5);
    let refracted = refract(vec3<f32>(0.0, 0.0, -1.0), normal3d, 1.0 / ior);
    let base_off = refracted.xy * rim_width * u_pass.p[3].x * (0.25 + 0.75 * bevel) * inv_dims;
    let disp = clamp(u_pass.p[3].y, 0.0, 1.0) * bevel;

    let sr = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 + disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sg = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sb = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 - disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    var rgb = vec3<f32>(sr.r, sg.g, sb.b);

    let luma = dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    rgb = clamp(mix(vec3<f32>(luma), rgb, max(u_pass.p[4].y, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0));
    let adaptive_tint = mix(u_pass.p[0].rgb, u_pass.p[0].rgb * 0.65 + vec3<f32>(0.04), dark_mode * 0.5);
    let tint_a = clamp(u_pass.p[0].a, 0.0, 1.0);
    rgb = mix(rgb, adaptive_tint, tint_a);

    let fresnel = (0.04 + 0.96 * pow(1.0 - clamp(normal3d.z, 0.0, 1.0), 4.0)) * clamp(u_pass.p[3].z, 0.0, 2.0);
    let light_dir = normalize(vec3<f32>(cos(u_pass.p[4].x), sin(u_pass.p[4].x), 0.72));
    let half_vec = normalize(light_dir + vec3<f32>(0.0, 0.0, 1.0));
    let spec_pow = pow(max(dot(normal3d, half_vec), 0.0), 28.0);
    let top_rim = exp(-dist_inside * 0.45) * clamp(-normal2d.y * 0.7 + 0.45, 0.0, 1.0);
    let specular = (spec_pow * 0.65 + top_rim * 0.55) * clamp(u_pass.p[3].w, 0.0, 2.0);

    let rim_col = mix(vec3<f32>(1.0), vec3<f32>(0.88, 0.93, 1.0), dark_mode);
    rgb = clamp(rgb + rim_col * (fresnel * 0.55 + specular), vec3<f32>(0.0), vec3<f32>(1.0));

    let border_band = clamp(1.0 - abs(d + 0.75), 0.0, 1.0) * contrast_t;
    let contrast_border = mix(vec3<f32>(0.12), vec3<f32>(0.96), dark_mode);
    rgb = mix(rgb, contrast_border, border_band * 0.85);

    var final_c = vec4<f32>(rgb, max(sg.a, clamp(tint_a + fresnel + specular, 0.85, 1.0)));
    if (reduce_t > 0.0) {
        final_c = mix(final_c, vec4<f32>(u_pass.p[1].rgb, 1.0), reduce_t);
        if (contrast_t > 0.0) {
            final_c = vec4<f32>(mix(final_c.rgb, contrast_border, border_band * 0.9), final_c.a);
        }
    }
    let out_a = clamp(final_c.a * coverage * opacity, 0.0, 1.0);
    return vec4<f32>(clamp(final_c.rgb, vec3<f32>(0.0), vec3<f32>(1.0)) * out_a, out_a);
}
""");
        return sb.ToString();
    }

    private static string BuildTransitionWgsl(EffectTransitionKind kind, bool hasMask, string? customWgsl)
    {
        var sb = new StringBuilder();
        EmitStandardHeader(sb, 2, hasMask ? 3 : 2);
        if (kind == EffectTransitionKind.CustomWgsl && !string.IsNullOrWhiteSpace(customWgsl))
        {
            sb.AppendLine(customWgsl);
            sb.AppendLine("""
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    return transition_main(uv, from_c, to_c, clamp(u_pass.p[0].y, 0.0, 1.0));
}
""");
            return sb.ToString();
        }

        sb.AppendLine("""
fn eg_tr_blur_from(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
fn eg_tr_blur_to(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex1, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let kind = u32(clamp(u_pass.p[0].x + 0.5, 0.0, 3.0));
    let progress = clamp(u_pass.p[0].y, 0.0, 1.0);
    let smooth_w = clamp(u_pass.p[0].z, 0.001, 0.5);
    if (kind == 3u) {
        let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
        let r = vec2<f32>(max(u_pass.p[1].x, 4.0) * sin(progress * 3.14159265)) / dims;
        return mix(eg_tr_blur_from(uv, r), eg_tr_blur_to(uv, r), progress);
    }
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
""");
        if (hasMask)
        {
            sb.AppendLine("""
    if (kind == 1u) {
        let mask_c = textureSampleLevel(u_tex2, u_sampler, uv, 0.0);
        let mask_luma = dot(mask_c.rgb, vec3<f32>(0.299, 0.587, 0.114));
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, mask_luma);
        return mix(from_c, to_c, t);
    }
""");
        }
        else
        {
            sb.AppendLine("""
    if (kind == 1u) {
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, to_c.a);
        return mix(from_c, to_c, t);
    }
""");
        }

        sb.AppendLine("""
    if (kind == 2u) {
        let dir = vec2<f32>(cos(u_pass.p[0].w), sin(u_pass.p[0].w));
        let proj = dot(uv - vec2<f32>(0.5), dir) + 0.5;
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, proj);
        return mix(from_c, to_c, t);
    }
    if (u_pass.p[1].y > 0.5) {
        let h = fract(sin(dot(floor(in.position.xy), vec2<f32>(12.9898, 78.233))) * 43758.5453);
        return mix(from_c, to_c, select(0.0, 1.0, h < progress));
    }
    return mix(from_c, to_c, progress);
}
""");
        return sb.ToString();
    }
}
