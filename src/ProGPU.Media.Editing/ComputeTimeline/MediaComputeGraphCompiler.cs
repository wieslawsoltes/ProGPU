using System.Collections.ObjectModel;

namespace ProGPU.Media.Editing;

/// <summary>
/// One topologically ordered execution step inside a <see cref="CompiledMediaComputeGraph"/>.
/// Carries pre-resolved input indices and an allocated transient GPU texture slot
/// so execution is O(N) with zero dictionary lookups or per-frame graph allocations.
/// </summary>
public sealed class CompiledMediaComputeStep
{
    internal CompiledMediaComputeStep(
        int stepIndex,
        MediaComputeNode node,
        int videoOutputSlot,
        int flowOutputSlot,
        IReadOnlyDictionary<string, int> inputStepByPort,
        IReadOnlyDictionary<string, string> inputSourcePortByPort)
    {
        StepIndex = stepIndex;
        Node = node;
        VideoOutputSlot = videoOutputSlot;
        FlowOutputSlot = flowOutputSlot;
        InputStepByPort = inputStepByPort;
        InputSourcePortByPort = inputSourcePortByPort;
    }

    public int StepIndex { get; }

    public MediaComputeNode Node { get; }

    /// <summary>
    /// Transient GPU video texture pool slot allocated for this step's video output,
    /// or -1 if this step does not produce a video texture (e.g., audio or output node).
    /// </summary>
    public int VideoOutputSlot { get; }

    /// <summary>
    /// Transient GPU optical-flow texture pool slot allocated for this step's flow output,
    /// or -1 if no downstream node consumes the flow field.
    /// </summary>
    public int FlowOutputSlot { get; }

    public IReadOnlyDictionary<string, int> InputStepByPort { get; }

    public IReadOnlyDictionary<string, string> InputSourcePortByPort { get; }

    public bool TryGetInputStep(string targetPort, out int sourceStepIndex) =>
        InputStepByPort.TryGetValue(targetPort, out sourceStepIndex);
}

/// <summary>
/// Immutable, validated, topologically sorted execution plan produced by
/// <see cref="MediaComputeGraphCompiler"/>. Performs dead-node elimination and
/// GPU texture live-range slot aliasing so multi-stage graphs execute with
/// minimal bounded VRAM residency.
/// </summary>
public sealed class CompiledMediaComputeGraph : IMediaCompositionComputeGraphSnapshot
{
    private readonly MediaComputeGraph _snapshotGraph;

    internal CompiledMediaComputeGraph(
        MediaComputeGraph snapshotGraph,
        IReadOnlyList<CompiledMediaComputeStep> steps,
        CompiledMediaComputeStep outputStep,
        int requiredVideoTextureSlots,
        int requiredFlowTextureSlots,
        bool hasOpticalFlowNodes,
        bool hasLutGradingNodes,
        bool hasVectorOverlayNodes,
        bool hasAudioPipeline)
    {
        _snapshotGraph = snapshotGraph;
        Steps = steps;
        OutputStep = outputStep;
        RequiredVideoTextureSlots = requiredVideoTextureSlots;
        RequiredFlowTextureSlots = requiredFlowTextureSlots;
        HasOpticalFlowNodes = hasOpticalFlowNodes;
        HasLutGradingNodes = hasLutGradingNodes;
        HasVectorOverlayNodes = hasVectorOverlayNodes;
        HasAudioPipeline = hasAudioPipeline;
    }

    public IReadOnlyList<CompiledMediaComputeStep> Steps { get; }

    public CompiledMediaComputeStep OutputStep { get; }

    public MediaTimelineOutputNode OutputNode => (MediaTimelineOutputNode)OutputStep.Node;

    public int NodeCount => Steps.Count;

    public int RequiredVideoTextureSlots { get; }

    public int RequiredFlowTextureSlots { get; }

    public bool HasOpticalFlowNodes { get; }

    public bool HasLutGradingNodes { get; }

    public bool HasVectorOverlayNodes { get; }

    public bool HasAudioPipeline { get; }

    public MediaComputeGraph CreateEditableClone() => _snapshotGraph.Clone();

    public string SerializeToJson() =>
        MediaComputeGraphSerializer.Serialize(_snapshotGraph);
}

/// <summary>
/// Validates and compiles a <see cref="MediaComputeGraph"/> into a deterministic
/// <see cref="CompiledMediaComputeGraph"/> via Kahn's topological sort, cycle
/// detection, reachability pruning, and live-range GPU texture slot allocation.
/// </summary>
public static class MediaComputeGraphCompiler
{
    public static CompiledMediaComputeGraph Compile(MediaComputeGraph sourceGraph)
    {
        ArgumentNullException.ThrowIfNull(sourceGraph);

        MediaComputeGraph graph = sourceGraph.Clone();
        if (graph.Nodes.Count == 0)
        {
            throw new InvalidOperationException("Cannot compile an empty MediaComputeGraph.");
        }

        // 1. Validate every node individually and locate the unique output node
        MediaTimelineOutputNode? outputNode = null;
        var nodesById = new Dictionary<string, MediaComputeNode>(graph.Nodes.Count, StringComparer.Ordinal);
        for (int index = 0; index < graph.Nodes.Count; index++)
        {
            MediaComputeNode node = graph.Nodes[index];
            node.Validate();
            nodesById.Add(node.Id, node);
            if (node is MediaTimelineOutputNode terminal)
            {
                if (outputNode is not null)
                {
                    throw new InvalidOperationException(
                        $"MediaComputeGraph contains multiple MediaTimelineOutputNode instances ('{outputNode.Id}' and '{terminal.Id}').");
                }
                outputNode = terminal;
            }
        }

        if (outputNode is null)
        {
            throw new InvalidOperationException(
                "MediaComputeGraph requires exactly one MediaTimelineOutputNode.");
        }

        // 2. Validate connections and build adjacency lists
        var incoming = new Dictionary<string, List<MediaComputeConnection>>(StringComparer.Ordinal);
        var outgoing = new Dictionary<string, List<MediaComputeConnection>>(StringComparer.Ordinal);
        foreach (MediaComputeNode node in graph.Nodes)
        {
            incoming[node.Id] = [];
            outgoing[node.Id] = [];
        }

        var inputPortWriters = new HashSet<(string NodeId, string Port)>();
        foreach (MediaComputeConnection conn in graph.Connections)
        {
            if (!nodesById.TryGetValue(conn.SourceNodeId, out MediaComputeNode? srcNode))
            {
                throw new InvalidOperationException(
                    $"Connection references unknown source node '{conn.SourceNodeId}'.");
            }
            if (!nodesById.TryGetValue(conn.TargetNodeId, out MediaComputeNode? dstNode))
            {
                throw new InvalidOperationException(
                    $"Connection references unknown target node '{conn.TargetNodeId}'.");
            }
            if (!srcNode.TryGetPort(conn.SourcePort, MediaComputePortDirection.Output, out MediaComputePort outPort))
            {
                throw new InvalidOperationException(
                    $"Node '{conn.SourceNodeId}' has no output port '{conn.SourcePort}'.");
            }
            if (!dstNode.TryGetPort(conn.TargetPort, MediaComputePortDirection.Input, out MediaComputePort inPort))
            {
                throw new InvalidOperationException(
                    $"Node '{conn.TargetNodeId}' has no input port '{conn.TargetPort}'.");
            }
            if (outPort.Kind != inPort.Kind)
            {
                throw new InvalidOperationException(
                    $"Port kind mismatch on connection '{conn.SourceNodeId}.{conn.SourcePort}' -> '{conn.TargetNodeId}.{conn.TargetPort}'.");
            }
            if (!inputPortWriters.Add((conn.TargetNodeId, conn.TargetPort)))
            {
                throw new InvalidOperationException(
                    $"Input port '{conn.TargetNodeId}.{conn.TargetPort}' has multiple incoming connections.");
            }

            incoming[conn.TargetNodeId].Add(conn);
            outgoing[conn.SourceNodeId].Add(conn);
        }

        // 3. Cycle detection over the full graph via Kahn's algorithm so cycles in
        //    disconnected subgraphs are still caught cleanly.
        var fullInDegree = new Dictionary<string, int>(StringComparer.Ordinal);
        var zeroQueue = new Queue<string>();
        foreach (MediaComputeNode node in graph.Nodes)
        {
            int degree = incoming[node.Id].Count;
            fullInDegree[node.Id] = degree;
            if (degree == 0)
            {
                zeroQueue.Enqueue(node.Id);
            }
        }

        int visitedFullCount = 0;
        while (zeroQueue.Count > 0)
        {
            string current = zeroQueue.Dequeue();
            visitedFullCount++;
            foreach (MediaComputeConnection edge in outgoing[current])
            {
                int nextDegree = fullInDegree[edge.TargetNodeId] - 1;
                fullInDegree[edge.TargetNodeId] = nextDegree;
                if (nextDegree == 0)
                {
                    zeroQueue.Enqueue(edge.TargetNodeId);
                }
            }
        }

        if (visitedFullCount != graph.Nodes.Count)
        {
            throw new InvalidOperationException(
                "MediaComputeGraph contains a cycle; compute timeline graphs must be acyclic DAGs.");
        }

        // 4. Backward reachability from outputNode (dead-node pruning)
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var reverseStack = new Stack<string>();
        reverseStack.Push(outputNode.Id);
        reachable.Add(outputNode.Id);
        while (reverseStack.Count > 0)
        {
            string current = reverseStack.Pop();
            foreach (MediaComputeConnection edge in incoming[current])
            {
                if (reachable.Add(edge.SourceNodeId))
                {
                    reverseStack.Push(edge.SourceNodeId);
                }
            }
        }

        // 5. Verify required inputs on all reachable nodes
        foreach (string nodeId in reachable)
        {
            MediaComputeNode node = nodesById[nodeId];
            IReadOnlyList<MediaComputePort> ports = node.Ports;
            for (int p = 0; p < ports.Count; p++)
            {
                MediaComputePort port = ports[p];
                if (port.Direction == MediaComputePortDirection.Input && port.IsRequired)
                {
                    bool connected = false;
                    List<MediaComputeConnection> edges = incoming[nodeId];
                    for (int e = 0; e < edges.Count; e++)
                    {
                        if (string.Equals(edges[e].TargetPort, port.Name, StringComparison.Ordinal))
                        {
                            connected = true;
                            break;
                        }
                    }
                    if (!connected)
                    {
                        throw new InvalidOperationException(
                            $"Required input port '{nodeId}.{port.Name}' is not connected.");
                    }
                }
            }
        }

        // 6. Deterministic topological sort of reachable nodes (preserving author order as tie-breaker)
        var authorOrder = new Dictionary<string, int>(graph.Nodes.Count, StringComparer.Ordinal);
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            authorOrder[graph.Nodes[i].Id] = i;
        }

        var reachableInDegree = new Dictionary<string, int>(reachable.Count, StringComparer.Ordinal);
        var ready = new PriorityQueue<string, int>();
        foreach (string nodeId in reachable)
        {
            int degree = 0;
            foreach (MediaComputeConnection edge in incoming[nodeId])
            {
                if (reachable.Contains(edge.SourceNodeId))
                {
                    degree++;
                }
            }
            reachableInDegree[nodeId] = degree;
            if (degree == 0)
            {
                ready.Enqueue(nodeId, authorOrder[nodeId]);
            }
        }

        var orderedIds = new List<string>(reachable.Count);
        while (ready.Count > 0)
        {
            string current = ready.Dequeue();
            orderedIds.Add(current);
            foreach (MediaComputeConnection edge in outgoing[current])
            {
                if (!reachable.Contains(edge.TargetNodeId))
                {
                    continue;
                }
                int nextDegree = reachableInDegree[edge.TargetNodeId] - 1;
                reachableInDegree[edge.TargetNodeId] = nextDegree;
                if (nextDegree == 0)
                {
                    ready.Enqueue(edge.TargetNodeId, authorOrder[edge.TargetNodeId]);
                }
            }
        }

        var stepIndexById = new Dictionary<string, int>(orderedIds.Count, StringComparer.Ordinal);
        for (int i = 0; i < orderedIds.Count; i++)
        {
            stepIndexById[orderedIds[i]] = i;
        }

        // 7. Live-range GPU texture slot allocation (linear-scan register allocator)
        //    so transient textures are aliased/reused once their last consumer finishes.
        var lastVideoConsumer = new int[orderedIds.Count];
        var lastFlowConsumer = new int[orderedIds.Count];
        Array.Fill(lastVideoConsumer, -1);
        Array.Fill(lastFlowConsumer, -1);

        for (int stepIdx = 0; stepIdx < orderedIds.Count; stepIdx++)
        {
            string id = orderedIds[stepIdx];
            foreach (MediaComputeConnection edge in incoming[id])
            {
                if (!stepIndexById.TryGetValue(edge.SourceNodeId, out int srcStep))
                {
                    continue;
                }
                MediaComputeNode srcNode = nodesById[edge.SourceNodeId];
                srcNode.TryGetPort(edge.SourcePort, MediaComputePortDirection.Output, out MediaComputePort outPort);
                if (outPort.Kind == MediaComputePortKind.VideoFrame)
                {
                    lastVideoConsumer[srcStep] = Math.Max(lastVideoConsumer[srcStep], stepIdx);
                }
                else if (outPort.Kind == MediaComputePortKind.OpticalFlowField)
                {
                    lastFlowConsumer[srcStep] = Math.Max(lastFlowConsumer[srcStep], stepIdx);
                }
            }
        }

        int[] videoSlots = AllocateSlots(lastVideoConsumer, out int totalVideoSlots);
        int[] flowSlots = AllocateSlots(lastFlowConsumer, out int totalFlowSlots);

        // 8. Build immutable CompiledMediaComputeSteps
        var steps = new CompiledMediaComputeStep[orderedIds.Count];
        bool hasOpticalFlow = false;
        bool hasLut = false;
        bool hasVector = false;
        bool hasAudio = false;
        CompiledMediaComputeStep? compiledOutput = null;

        for (int stepIdx = 0; stepIdx < orderedIds.Count; stepIdx++)
        {
            string id = orderedIds[stepIdx];
            MediaComputeNode node = nodesById[id];
            switch (node)
            {
                case MediaOpticalFlowRetimeNode:
                    hasOpticalFlow = true;
                    break;
                case MediaColorGradeNode:
                    hasLut = true;
                    break;
                case MediaVectorOverlayNode:
                    hasVector = true;
                    break;
                case MediaAudioSourceNode or MediaAudioMixNode:
                    hasAudio = true;
                    break;
            }

            var inputStepMap = new Dictionary<string, int>(StringComparer.Ordinal);
            var inputPortMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (MediaComputeConnection edge in incoming[id])
            {
                if (stepIndexById.TryGetValue(edge.SourceNodeId, out int srcStep))
                {
                    inputStepMap[edge.TargetPort] = srcStep;
                    inputPortMap[edge.TargetPort] = edge.SourcePort;
                }
            }

            var step = new CompiledMediaComputeStep(
                stepIdx,
                node,
                videoSlots[stepIdx],
                flowSlots[stepIdx],
                new ReadOnlyDictionary<string, int>(inputStepMap),
                new ReadOnlyDictionary<string, string>(inputPortMap));
            steps[stepIdx] = step;
            if (ReferenceEquals(node, outputNode))
            {
                compiledOutput = step;
            }
        }

        return new CompiledMediaComputeGraph(
            graph,
            Array.AsReadOnly(steps),
            compiledOutput!,
            totalVideoSlots,
            totalFlowSlots,
            hasOpticalFlow,
            hasLut,
            hasVector,
            hasAudio);
    }

    private static int[] AllocateSlots(int[] lastConsumer, out int totalSlots)
    {
        var assigned = new int[lastConsumer.Length];
        Array.Fill(assigned, -1);
        var freeSlots = new List<int>();
        var active = new List<(int Slot, int LastUseStep)>();
        int nextSlot = 0;

        for (int stepIdx = 0; stepIdx < lastConsumer.Length; stepIdx++)
        {
            // Allocate output slot for stepIdx if it has any downstream consumer.
            // Note: we release inputs strictly AFTER allocating this step's output
            // so a compute pass NEVER aliases its own input and output texture!
            if (lastConsumer[stepIdx] >= 0)
            {
                int slot;
                if (freeSlots.Count > 0)
                {
                    slot = freeSlots[^1];
                    freeSlots.RemoveAt(freeSlots.Count - 1);
                }
                else
                {
                    slot = nextSlot++;
                }
                assigned[stepIdx] = slot;
                active.Add((slot, lastConsumer[stepIdx]));
            }

            // Retire any slots whose final consumer was this step
            for (int i = active.Count - 1; i >= 0; i--)
            {
                if (active[i].LastUseStep <= stepIdx)
                {
                    freeSlots.Add(active[i].Slot);
                    active.RemoveAt(i);
                }
            }
        }

        totalSlots = nextSlot;
        return assigned;
    }
}
