using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Scene.Cad3D;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;
using WgpuColor = Silk.NET.WebGPU.Color;

namespace ProGPU.Scene.Extensions
{
    /// <summary>
    /// Engineering-grade GPU-driven 3D &amp; CAD viewport pipeline supporting mega-buffer
    /// indirect instancing, bindless glTF 2.0 PBR materials, frustum/section/Hi-Z occlusion
    /// compute culling, analytic clipping &amp; stencil-capped section planes, Weighted Blended OIT,
    /// storage-pulled anti-aliased wireframes, and CAD feature edge/selection highlight passes.
    /// </summary>
    public sealed unsafe class CadViewport3DExtensionPipeline : ICompositorExtension
    {
        private const uint UniformSlotBytes = 1024u;
        private const uint UniformStagingSlots = 10u; // 0=Main, 1=OccluderPrepass, 2..9=SectionCap0..7
        private const uint BatchUniformStride = 256u;
        private const uint MaxHiZMipLevels = 12u;

        private static readonly string HiZBuildShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadHiZBuild.wgsl");
        private static readonly string CullComputeShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadCullCompute.wgsl");
        private static readonly string PbrSurfaceShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadPbrSurface.wgsl");
        private static readonly string OitCompositeShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadOitComposite.wgsl");
        private static readonly string WireframeShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadWireframe.wgsl");
        private static readonly string EdgeHighlightShaderCode =
            ShaderResource.Load(typeof(CadViewport3DExtensionPipeline), "CadEdgeHighlight.wgsl");

        private readonly record struct BatchKey(int MeshIndex, bool DoubleSided, bool TransparentOit);

        private sealed class CompiledBatchInfo
        {
            public int MeshIndex;
            public bool DoubleSided;
            public bool TransparentOit;
            public bool CastSectionCap;
            public bool HasOccluders;
            public uint FirstIndex;
            public uint IndexCount;
            public int BaseVertex;
            public uint EdgeOffset;
            public uint EdgeCount;
            public uint FirstVisibleSlot;
            public uint InstanceCapacity;
        }

        private sealed class PendingReadback
        {
            public CadViewportGpuState State = null!;
            public CadFrameMetrics BaseMetrics;
            public CadFrameMetricsTarget? Target;
        }

        private sealed class CadViewportGpuState : IDisposable
        {
            public readonly WgpuContext Context;
            public readonly GpuBuffer UniformsBuffer;
            public readonly GpuBuffer UniformsStagingBuffer;
            public readonly GpuBuffer CullStatsBuffer;
            public readonly GpuBuffer CullStatsReadbackBuffer;
            public readonly GpuBuffer HiZLevelParamsBuffer;

            public GpuBuffer? VertexBuffer;
            public GpuBuffer? IndexBuffer;
            public GpuBuffer? EdgeBuffer;
            public GpuBuffer? MaterialBuffer;
            public GpuBuffer? LightBuffer;
            public GpuBuffer? InstanceBuffer;
            public GpuBuffer? MeshBatchBuffer;
            public GpuBuffer? BatchDrawInfoBuffer;
            public GpuBuffer? IndexedIndirectBuffer;
            public GpuBuffer? WireframeIndirectBuffer;
            public GpuBuffer? EdgeIndirectBuffer;
            public GpuBuffer? VisibleInstanceIdsBuffer;

            public ulong UploadedGeometryGeneration;
            public int UploadedVertexCount;
            public int UploadedIndexCount;
            public int UploadedEdgeCount;

            // Owned Hi-Z pyramid & depth/OIT offscreen attachments
            public GpuTexture? OwnedDepthTexture;
            public TextureView* DepthOnlyView;
            public GpuTexture? CachedDepthSource;
            public uint CachedDepthSourceViewGen;

            public GpuTexture? HiZTexture;
            public TextureView* HiZFullView;
            public nint[] HiZMipViews = Array.Empty<nint>();
            public uint HiZWidth;
            public uint HiZHeight;
            public uint HiZMipCount;
            public bool HasValidHiZ;

            public GpuTexture? OitAccumTexture;
            public GpuTexture? OitRevealTexture;
            public uint OitWidth;
            public uint OitHeight;
            public uint OitSampleCount;

            public BindGroup* CullBindGroup;
            public BindGroup* SurfaceSceneBindGroup;
            public BindGroup* BatchDrawBindGroup;
            public BindGroup* WireframeBindGroup;
            public BindGroup* EdgeBindGroup;
            public BindGroup* OitCompositeBindGroup;
            public int BindGroupGeneration = -1;
            public int OitBindGroupGeneration = -1;

            public CadViewportGpuState(WgpuContext context)
            {
                Context = context;
                UniformsBuffer = new GpuBuffer(
                    context,
                    UniformSlotBytes,
                    BufferUsage.Uniform | BufferUsage.CopyDst,
                    "CAD Viewport Uniforms");
                UniformsStagingBuffer = new GpuBuffer(
                    context,
                    UniformSlotBytes * UniformStagingSlots,
                    BufferUsage.CopySrc | BufferUsage.CopyDst,
                    "CAD Viewport Uniforms Staging");
                CullStatsBuffer = new GpuBuffer(
                    context,
                    (uint)Unsafe.SizeOf<GpuCadCullStats>(),
                    BufferUsage.Storage | BufferUsage.CopySrc | BufferUsage.CopyDst,
                    "CAD GPU Cull Stats");
                CullStatsReadbackBuffer = new GpuBuffer(
                    context,
                    (uint)Unsafe.SizeOf<GpuCadCullStats>(),
                    BufferUsage.CopyDst | BufferUsage.MapRead,
                    "CAD GPU Cull Stats Readback");
                HiZLevelParamsBuffer = new GpuBuffer(
                    context,
                    MaxHiZMipLevels * BatchUniformStride,
                    BufferUsage.Uniform | BufferUsage.CopyDst,
                    "CAD Hi-Z Level Params");
            }

            public void ReleaseBindGroups()
            {
                if (Context.IsDisposed)
                {
                    CullBindGroup = null;
                    SurfaceSceneBindGroup = null;
                    BatchDrawBindGroup = null;
                    WireframeBindGroup = null;
                    EdgeBindGroup = null;
                    OitCompositeBindGroup = null;
                    return;
                }
                IWebGpuApi wgpu = Context.Api;
                if (CullBindGroup != null) { wgpu.BindGroupRelease(CullBindGroup); CullBindGroup = null; }
                if (SurfaceSceneBindGroup != null) { wgpu.BindGroupRelease(SurfaceSceneBindGroup); SurfaceSceneBindGroup = null; }
                if (BatchDrawBindGroup != null) { wgpu.BindGroupRelease(BatchDrawBindGroup); BatchDrawBindGroup = null; }
                if (WireframeBindGroup != null) { wgpu.BindGroupRelease(WireframeBindGroup); WireframeBindGroup = null; }
                if (EdgeBindGroup != null) { wgpu.BindGroupRelease(EdgeBindGroup); EdgeBindGroup = null; }
                if (OitCompositeBindGroup != null) { wgpu.BindGroupRelease(OitCompositeBindGroup); OitCompositeBindGroup = null; }
                BindGroupGeneration = -1;
                OitBindGroupGeneration = -1;
            }

            public void ReleaseHiZ()
            {
                if (!Context.IsDisposed)
                {
                    IWebGpuApi wgpu = Context.Api;
                    if (HiZFullView != null) { wgpu.TextureViewRelease(HiZFullView); HiZFullView = null; }
                    for (int i = 0; i < HiZMipViews.Length; i++)
                    {
                        if (HiZMipViews[i] != 0)
                        {
                            wgpu.TextureViewRelease((TextureView*)HiZMipViews[i]);
                        }
                    }
                }
                HiZMipViews = Array.Empty<nint>();
                HiZTexture?.Dispose();
                HiZTexture = null;
                HiZWidth = 0;
                HiZHeight = 0;
                HiZMipCount = 0;
                HasValidHiZ = false;
            }

            public void ReleaseDepthViews()
            {
                if (!Context.IsDisposed && DepthOnlyView != null)
                {
                    Context.Api.TextureViewRelease(DepthOnlyView);
                }
                DepthOnlyView = null;
                CachedDepthSource = null;
                CachedDepthSourceViewGen = 0;
                OwnedDepthTexture?.Dispose();
                OwnedDepthTexture = null;
            }

            public void ReleaseOitTargets()
            {
                if (!Context.IsDisposed && OitCompositeBindGroup != null)
                {
                    Context.Api.BindGroupRelease(OitCompositeBindGroup);
                    OitCompositeBindGroup = null;
                }
                OitBindGroupGeneration = -1;
                OitAccumTexture?.Dispose();
                OitAccumTexture = null;
                OitRevealTexture?.Dispose();
                OitRevealTexture = null;
                OitWidth = 0;
                OitHeight = 0;
                OitSampleCount = 0;
            }

            public void Dispose()
            {
                ReleaseBindGroups();
                ReleaseHiZ();
                ReleaseDepthViews();
                ReleaseOitTargets();

                UniformsBuffer.Dispose();
                UniformsStagingBuffer.Dispose();
                CullStatsBuffer.Dispose();
                CullStatsReadbackBuffer.Dispose();
                HiZLevelParamsBuffer.Dispose();
                VertexBuffer?.Dispose();
                IndexBuffer?.Dispose();
                EdgeBuffer?.Dispose();
                MaterialBuffer?.Dispose();
                LightBuffer?.Dispose();
                InstanceBuffer?.Dispose();
                MeshBatchBuffer?.Dispose();
                BatchDrawInfoBuffer?.Dispose();
                IndexedIndirectBuffer?.Dispose();
                WireframeIndirectBuffer?.Dispose();
                EdgeIndirectBuffer?.Dispose();
                VisibleInstanceIdsBuffer?.Dispose();
            }
        }

        private WgpuContext? _context;
        private CadTextureArrayPool? _textureArrayPool;
        private readonly List<CadViewportGpuState> _viewportStates = new();
        private readonly List<nint> _pendingCommandBuffers = new();
        private readonly List<PendingReadback> _pendingReadbacks = new();
        private int _compileIndex;

        // Shared layouts & pipelines
        private BindGroupLayout* _cullBindGroupLayout;
        private PipelineLayout* _cullPipelineLayout;
        private ComputePipeline* _resetIndirectPipeline;
        private ComputePipeline* _cullInstancesPipeline;

        private BindGroupLayout* _hizDstLayout;
        private BindGroupLayout* _hizSrcDepth2DLayout;
        private BindGroupLayout* _hizSrcDepthMsaaLayout;
        private BindGroupLayout* _hizSrcMipLayout;
        private PipelineLayout* _hizCopyDepthLayout;
        private PipelineLayout* _hizCopyDepthMsaaLayout;
        private PipelineLayout* _hizDownsampleLayout;
        private ComputePipeline* _hizCopyDepthPipeline;
        private ComputePipeline* _hizCopyDepthMsaaPipeline;
        private ComputePipeline* _hizDownsamplePipeline;

        private BindGroupLayout* _surfaceSceneLayout;
        private BindGroupLayout* _surfaceTextureArrayLayout;
        private BindGroupLayout* _batchDrawLayout;
        private PipelineLayout* _surfacePipelineLayout;
        private BindGroup* _textureArrayBindGroup;

        private BindGroupLayout* _wireframeLayout;
        private PipelineLayout* _wireframePipelineLayout;

        private BindGroupLayout* _edgeLayout;
        private PipelineLayout* _edgePipelineLayout;

        private BindGroupLayout* _oitCompositeSingleLayout;
        private BindGroupLayout* _oitCompositeMsaaLayout;
        private PipelineLayout* _oitCompositeSinglePipelineLayout;
        private PipelineLayout* _oitCompositeMsaaPipelineLayout;

        private TextureFormat _pipelineColorFormat = TextureFormat.Rgba8Unorm;
        private RenderPipeline* _opaqueBackCullSingle;
        private RenderPipeline* _opaqueBackCullMsaa;
        private RenderPipeline* _opaqueDoubleSidedSingle;
        private RenderPipeline* _opaqueDoubleSidedMsaa;
        private RenderPipeline* _alphaBlendSingle;
        private RenderPipeline* _alphaBlendMsaa;
        private RenderPipeline* _depthPrepassSingle;
        private RenderPipeline* _depthPrepassMsaa;
        private RenderPipeline* _depthPrepassDoubleSidedSingle;
        private RenderPipeline* _depthPrepassDoubleSidedMsaa;
        private RenderPipeline* _sectionStencilSingle;
        private RenderPipeline* _sectionStencilMsaa;
        private RenderPipeline* _sectionCapSingle;
        private RenderPipeline* _sectionCapMsaa;
        private RenderPipeline* _oitAccumSingle;
        private RenderPipeline* _oitAccumMsaa;
        private RenderPipeline* _oitCompositeSingle;
        private RenderPipeline* _oitCompositeMsaa;
        private RenderPipeline* _wireframeSingle;
        private RenderPipeline* _wireframeMsaa;
        private RenderPipeline* _edgeVisibleSingle;
        private RenderPipeline* _edgeVisibleMsaa;
        private RenderPipeline* _edgeOccludedSingle;
        private RenderPipeline* _edgeOccludedMsaa;
        private RenderPipeline* _edgeHighlightSingle;
        private RenderPipeline* _edgeHighlightMsaa;
        private RenderPipeline* _edgeHighlightXRaySingle;
        private RenderPipeline* _edgeHighlightXRayMsaa;

        public CadFrameMetrics LastFrameMetrics { get; private set; }

        public void BeginFrame(Compositor compositor)
        {
            _compileIndex = 0;
            _pendingReadbacks.Clear();
            _textureArrayPool?.BeginFrame();
            if (_pendingCommandBuffers.Count > 0 && _context != null && !_context.IsDisposed)
            {
                IWebGpuApi wgpu = _context.Api;
                for (int i = 0; i < _pendingCommandBuffers.Count; i++)
                {
                    wgpu.CommandBufferRelease((CommandBuffer*)_pendingCommandBuffers[i]);
                }
            }
            _pendingCommandBuffers.Clear();
        }

        public void Compile(
            Compositor compositor,
            IRenderDataProvider? provider,
            Matrix4x4 transform,
            ref RenderCommand cmd)
        {
            if (cmd.DataParam is not CadViewportPayload payload ||
                payload.ColorTexture == null ||
                payload.Meshes.Count == 0 ||
                payload.Instances.Count == 0)
            {
                return;
            }

            _context = compositor.Context;
            IWebGpuApi wgpu = _context.Api;
            Device* device = _context.Device;
            uint sampleCount = payload.SampleCount is 1 or 4 ? payload.SampleCount : 1u;
            bool hasMsaaTarget = sampleCount == 4 && payload.MsaaColorTexture != null;
            if (!hasMsaaTarget)
            {
                sampleCount = 1u;
            }

            EnsureSharedLayoutsAndPool(compositor);

            while (_viewportStates.Count <= _compileIndex)
            {
                _viewportStates.Add(new CadViewportGpuState(_context));
            }
            CadViewportGpuState state = _viewportStates[_compileIndex++];

            uint width = Math.Max(1u, payload.ColorTexture.Width);
            uint height = Math.Max(1u, payload.ColorTexture.Height);

            // 1. Ensure depth attachment with TextureBinding capability (for Hi-Z) + DepthOnly view
            GpuTexture activeDepth = EnsureDepthWithBinding(state, payload, width, height, sampleCount);

            // 2. Ensure Hi-Z pyramid (1x1 sentinel when Hi-Z disabled so cull bind group always binds cleanly)
            bool hizRequested = payload.CullingMode.HasFlag(CadCullingMode.HiZOcclusion);
            EnsureHiZPyramid(state, hizRequested ? width : 1u, hizRequested ? height : 1u);

            // 3. Build mega-buffer geometry arena (vertices, indices, CAD feature edges)
            ulong geometryUploadBytes = UploadMegaGeometryIfNeeded(state, payload, out int[] meshVertexOffsets, out int[] meshIndexOffsets, out int[] meshEdgeOffsets);

            // 4. Upload bindless PBR material table + texture array layers
            ulong materialUploadBytes = UploadMaterials(state, payload, out bool[] materialDoubleSided, out bool[] materialTransparent);

            // 5. Upload lights
            UploadLights(state, payload);

            // 6. Group instances into GPU indirect draw batches and build instance/batch/dynamic-draw buffers
            bool anyBackfaceHatch = HasAnyClippingFlag(payload.ClippingPlanes, CadSectionPlaneFlags.BackfaceHatch);
            BuildBatchesAndUploadInstances(
                state,
                payload,
                meshVertexOffsets,
                meshIndexOffsets,
                meshEdgeOffsets,
                materialDoubleSided,
                materialTransparent,
                anyBackfaceHatch,
                out List<CompiledBatchInfo> batches,
                out bool hasOpaqueBatches,
                out bool hasTransparentBatches,
                out bool hasOccluderBatches,
                out bool hasAnyEdges,
                out bool hasAnyWireframe,
                out bool hasAnyHighlighted,
                out Vector3 sceneBoundsCenter,
                out float sceneBoundsRadius,
                out ulong instanceUploadBytes);

            bool useOit = hasTransparentBatches && payload.TransparencyMode == CadTransparencyMode.WeightedBlendedOit;
            if (useOit)
            {
                EnsureOitTargets(state, width, height, sampleCount);
            }

            // 7. Build staging uniforms (Main, OccluderPrepass, and any StencilCap planes)
            List<int> stencilCapPlanes = CollectStencilCapPlanes(payload.ClippingPlanes);
            bool useSingleFramePrepass = hizRequested &&
                hasOccluderBatches &&
                (payload.CullingMode.HasFlag(CadCullingMode.SingleFrameDepthPrepass) || !state.HasValidHiZ);
            bool useHiZThisFrame = hizRequested && (state.HasValidHiZ || useSingleFramePrepass);

            UploadUniformsStaging(
                state,
                payload,
                width,
                height,
                batches.Count,
                useOit,
                useHiZThisFrame,
                hasAnyWireframe,
                sceneBoundsCenter,
                sceneBoundsRadius,
                stencilCapPlanes);

            // 8. Refresh bind groups if any underlying buffer/texture recreated
            EnsureViewportBindGroups(state, useOit, sampleCount);

            // 9. Acquire only demanded GPU pipelines
            EnsureComputePipelines(compositor, hizRequested, sampleCount);
            EnsureRenderPipelines(
                compositor,
                payload.ColorTexture.Format,
                sampleCount,
                hasOpaqueBatches,
                hasTransparentBatches,
                useSingleFramePrepass,
                stencilCapPlanes.Count > 0,
                useOit,
                hasAnyWireframe,
                hasAnyEdges,
                payload.EdgeHighlightStyle,
                hasAnyHighlighted);

            // 10. Record complete GPU-driven multi-pass command buffer
            CommandEncoder* encoder = CreateCommandEncoder(wgpu, device, "CAD Viewport3D Encoder");
            bool supportsIndirect = wgpu is IWebGpuRenderPassExtendedApi;
            var extendedApi = wgpu as IWebGpuRenderPassExtendedApi;
            int indirectDrawCalls = 0;

            // 10a. Optional single-frame occluder depth prepass + Hi-Z pyramid generation
            if (useSingleFramePrepass && supportsIndirect)
            {
                wgpu.CommandEncoderCopyBufferToBuffer(
                    encoder,
                    state.UniformsStagingBuffer.BufferPtr,
                    UniformSlotBytes,
                    state.UniformsBuffer.BufferPtr,
                    0,
                    UniformSlotBytes);

                EncodeComputeCull(wgpu, encoder, state, batches.Count, payload.Instances.Count);

                RenderPassEncoder* prepass = BeginDepthPrepass(wgpu, encoder, activeDepth);
                wgpu.RenderPassEncoderSetBindGroup(prepass, 0, state.SurfaceSceneBindGroup, 0, null);
                wgpu.RenderPassEncoderSetBindGroup(prepass, 1, _textureArrayBindGroup, 0, null);
                wgpu.RenderPassEncoderSetVertexBuffer(prepass, 0, state.VertexBuffer!.BufferPtr, 0, state.VertexBuffer.Size);
                wgpu.RenderPassEncoderSetIndexBuffer(prepass, state.IndexBuffer!.BufferPtr, IndexFormat.Uint32, 0, state.IndexBuffer.Size);

                RenderPipeline* activePrepassPipe = null;
                for (int b = 0; b < batches.Count; b++)
                {
                    if (!batches[b].HasOccluders || batches[b].TransparentOit)
                    {
                        continue;
                    }
                    RenderPipeline* reqPrepass = batches[b].DoubleSided
                        ? (sampleCount == 4 ? _depthPrepassDoubleSidedMsaa : _depthPrepassDoubleSidedSingle)
                        : (sampleCount == 4 ? _depthPrepassMsaa : _depthPrepassSingle);
                    if (reqPrepass != activePrepassPipe)
                    {
                        wgpu.RenderPassEncoderSetPipeline(prepass, reqPrepass);
                        activePrepassPipe = reqPrepass;
                    }
                    uint dynOffset = (uint)b * BatchUniformStride;
                    wgpu.RenderPassEncoderSetBindGroup(prepass, 2, state.BatchDrawBindGroup, 1, &dynOffset);
                    IssueIndexedDraw(wgpu, extendedApi, prepass, state, batches[b], b);
                    indirectDrawCalls++;
                }

                wgpu.RenderPassEncoderEnd(prepass);
                wgpu.RenderPassEncoderRelease(prepass);

                EncodeHiZPyramidBuild(wgpu, device, encoder, state, width, height, sampleCount);
                state.HasValidHiZ = true;
            }

            // 10b. Main GPU Compute Culling & Indirect Draw Compaction
            wgpu.CommandEncoderCopyBufferToBuffer(
                encoder,
                state.UniformsStagingBuffer.BufferPtr,
                0,
                state.UniformsBuffer.BufferPtr,
                0,
                UniformSlotBytes);

            if (supportsIndirect)
            {
                EncodeComputeCull(wgpu, encoder, state, batches.Count, payload.Instances.Count);
            }

            if (payload.EnableCullingReadback)
            {
                wgpu.CommandEncoderCopyBufferToBuffer(
                    encoder,
                    state.CullStatsBuffer.BufferPtr,
                    0,
                    state.CullStatsReadbackBuffer.BufferPtr,
                    0,
                    (uint)Unsafe.SizeOf<GpuCadCullStats>());
            }

            // 10c. Main Opaque PBR Pass (+ Section Caps + MSAA Wireframe/Edges when 4x MSAA)
            bool hasOverlayToDraw = hasAnyWireframe ||
                (hasAnyEdges && payload.EdgeHighlightStyle.Display != CadEdgeDisplayFlags.None);
            bool hasStencilCapWork = stencilCapPlanes.Count > 0 && hasOpaqueBatches;
            bool drawOverlayInMainPass = sampleCount == 4 || !useOit;
            bool needSortedAlpha = hasTransparentBatches && !useOit;
            bool deferSortedAlphaAfterCaps = needSortedAlpha && hasStencilCapWork;
            bool needPostCapOverlay = drawOverlayInMainPass && hasStencilCapWork && hasOverlayToDraw;
            bool needPostCapPass = deferSortedAlphaAfterCaps || needPostCapOverlay;
            {
                RenderPassEncoder* mainPass = BeginColorDepthPass(
                    wgpu,
                    encoder,
                    payload.ColorTexture,
                    hasMsaaTarget ? payload.MsaaColorTexture : null,
                    activeDepth,
                    clearColor: true,
                    payload.ClearColor,
                    clearDepth: true,
                    storeMsaaColor: hasStencilCapWork);

                if (hasOpaqueBatches)
                {
                    wgpu.RenderPassEncoderSetBindGroup(mainPass, 0, state.SurfaceSceneBindGroup, 0, null);
                    wgpu.RenderPassEncoderSetBindGroup(mainPass, 1, _textureArrayBindGroup, 0, null);
                    wgpu.RenderPassEncoderSetVertexBuffer(mainPass, 0, state.VertexBuffer!.BufferPtr, 0, state.VertexBuffer.Size);
                    wgpu.RenderPassEncoderSetIndexBuffer(mainPass, state.IndexBuffer!.BufferPtr, IndexFormat.Uint32, 0, state.IndexBuffer.Size);

                    RenderPipeline* activePipe = null;
                    for (int b = 0; b < batches.Count; b++)
                    {
                        CompiledBatchInfo batch = batches[b];
                        if (batch.TransparentOit)
                        {
                            continue;
                        }
                        RenderPipeline* required = batch.DoubleSided
                            ? (sampleCount == 4 ? _opaqueDoubleSidedMsaa : _opaqueDoubleSidedSingle)
                            : (sampleCount == 4 ? _opaqueBackCullMsaa : _opaqueBackCullSingle);
                        if (required != activePipe)
                        {
                            wgpu.RenderPassEncoderSetPipeline(mainPass, required);
                            activePipe = required;
                        }
                        uint dynOffset = (uint)b * BatchUniformStride;
                        wgpu.RenderPassEncoderSetBindGroup(mainPass, 2, state.BatchDrawBindGroup, 1, &dynOffset);
                        IssueIndexedDraw(wgpu, extendedApi, mainPass, state, batch, b);
                        indirectDrawCalls++;
                    }
                }

                // Sorted-alpha transparency fallback (when WBOIT is disabled and no stencil caps precede it)
                if (needSortedAlpha && !deferSortedAlphaAfterCaps)
                {
                    indirectDrawCalls += EncodeSortedAlphaPass(
                        wgpu,
                        extendedApi,
                        mainPass,
                        state,
                        batches,
                        sampleCount);
                }

                if (drawOverlayInMainPass && !hasStencilCapWork && hasOverlayToDraw)
                {
                    indirectDrawCalls += EncodeWireframeAndEdgePasses(
                        wgpu,
                        extendedApi,
                        mainPass,
                        state,
                        batches,
                        payload,
                        sampleCount,
                        hasAnyWireframe,
                        hasAnyEdges,
                        hasAnyHighlighted);
                }

                wgpu.RenderPassEncoderEnd(mainPass);
                wgpu.RenderPassEncoderRelease(mainPass);
            }

            // 10d. Analytic Stencil Solid Section Cap Passes (exact per-plane stencil parity + cross-hatch cap)
            if (hasStencilCapWork)
            {
                for (int pIdx = 0; pIdx < stencilCapPlanes.Count; pIdx++)
                {
                    int planeSlot = stencilCapPlanes[pIdx];
                    wgpu.CommandEncoderCopyBufferToBuffer(
                        encoder,
                        state.UniformsStagingBuffer.BufferPtr,
                        (uint)(2 + planeSlot) * UniformSlotBytes,
                        state.UniformsBuffer.BufferPtr,
                        0,
                        UniformSlotBytes);

                    bool keepMsaaAfterCap = (pIdx + 1 < stencilCapPlanes.Count) || needPostCapPass;
                    RenderPassEncoder* capPass = BeginColorDepthPass(
                        wgpu,
                        encoder,
                        payload.ColorTexture,
                        hasMsaaTarget ? payload.MsaaColorTexture : null,
                        activeDepth,
                        clearColor: false,
                        payload.ClearColor,
                        clearDepth: false,
                        storeMsaaColor: keepMsaaAfterCap,
                        clearStencil: true);

                    // Step 1: Stencil parity over closed solid meshes
                    RenderPipeline* stencilPipe = sampleCount == 4 ? _sectionStencilMsaa : _sectionStencilSingle;
                    wgpu.RenderPassEncoderSetPipeline(capPass, stencilPipe);
                    wgpu.RenderPassEncoderSetBindGroup(capPass, 0, state.SurfaceSceneBindGroup, 0, null);
                    wgpu.RenderPassEncoderSetBindGroup(capPass, 1, _textureArrayBindGroup, 0, null);
                    wgpu.RenderPassEncoderSetVertexBuffer(capPass, 0, state.VertexBuffer!.BufferPtr, 0, state.VertexBuffer.Size);
                    wgpu.RenderPassEncoderSetIndexBuffer(capPass, state.IndexBuffer!.BufferPtr, IndexFormat.Uint32, 0, state.IndexBuffer.Size);
                    for (int b = 0; b < batches.Count; b++)
                    {
                        CompiledBatchInfo batch = batches[b];
                        if (batch.TransparentOit || !batch.CastSectionCap)
                        {
                            continue;
                        }
                        uint dynOffset = (uint)b * BatchUniformStride;
                        wgpu.RenderPassEncoderSetBindGroup(capPass, 2, state.BatchDrawBindGroup, 1, &dynOffset);
                        IssueIndexedDraw(wgpu, extendedApi, capPass, state, batch, b);
                        indirectDrawCalls++;
                    }

                    // Step 2: Section cap quad where stencil != 0
                    RenderPipeline* capQuadPipe = sampleCount == 4 ? _sectionCapMsaa : _sectionCapSingle;
                    wgpu.RenderPassEncoderSetPipeline(capPass, capQuadPipe);
                    wgpu.RenderPassEncoderSetStencilReference(capPass, 0);
                    wgpu.RenderPassEncoderSetBindGroup(capPass, 0, state.SurfaceSceneBindGroup, 0, null);
                    wgpu.RenderPassEncoderSetBindGroup(capPass, 1, _textureArrayBindGroup, 0, null);
                    uint zeroOffset = 0;
                    wgpu.RenderPassEncoderSetBindGroup(capPass, 2, state.BatchDrawBindGroup, 1, &zeroOffset);
                    wgpu.RenderPassEncoderDraw(capPass, 6, 1, 0, 0);
                    indirectDrawCalls++;

                    wgpu.RenderPassEncoderEnd(capPass);
                    wgpu.RenderPassEncoderRelease(capPass);
                }

                // Restore main uniforms for downstream OIT/wireframe/edge passes
                wgpu.CommandEncoderCopyBufferToBuffer(
                    encoder,
                    state.UniformsStagingBuffer.BufferPtr,
                    0,
                    state.UniformsBuffer.BufferPtr,
                    0,
                    UniformSlotBytes);

                if (needPostCapPass)
                {
                    RenderPassEncoder* postCapPass = BeginColorDepthPass(
                        wgpu,
                        encoder,
                        payload.ColorTexture,
                        hasMsaaTarget ? payload.MsaaColorTexture : null,
                        activeDepth,
                        clearColor: false,
                        payload.ClearColor,
                        clearDepth: false,
                        storeMsaaColor: false);
                    if (deferSortedAlphaAfterCaps)
                    {
                        indirectDrawCalls += EncodeSortedAlphaPass(
                            wgpu,
                            extendedApi,
                            postCapPass,
                            state,
                            batches,
                            sampleCount);
                    }
                    if (needPostCapOverlay)
                    {
                        indirectDrawCalls += EncodeWireframeAndEdgePasses(
                            wgpu,
                            extendedApi,
                            postCapPass,
                            state,
                            batches,
                            payload,
                            sampleCount,
                            hasAnyWireframe,
                            hasAnyEdges,
                            hasAnyHighlighted);
                    }
                    wgpu.RenderPassEncoderEnd(postCapPass);
                    wgpu.RenderPassEncoderRelease(postCapPass);
                }
            }

            // 10e. Update Hi-Z pyramid from the completed opaque depth buffer for next-frame occlusion culling
            if (hizRequested)
            {
                EncodeHiZPyramidBuild(wgpu, device, encoder, state, width, height, sampleCount);
                state.HasValidHiZ = true;
            }

            // 10f. Weighted Blended Order-Independent Transparency (WBOIT) Accumulation + Fullscreen Resolve
            if (useOit)
            {
                // Accumulation pass into dual MRT (Rgba16float accum + R16float revealage) against opaque depth
                var oitAttachments = stackalloc RenderPassColorAttachment[2];
                oitAttachments[0] = new RenderPassColorAttachment
                {
                    View = state.OitAccumTexture!.ViewPtr,
                    ResolveTarget = null,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = new WgpuColor { R = 0.0, G = 0.0, B = 0.0, A = 0.0 },
                };
                oitAttachments[1] = new RenderPassColorAttachment
                {
                    View = state.OitRevealTexture!.ViewPtr,
                    ResolveTarget = null,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = new WgpuColor { R = 1.0, G = 1.0, B = 1.0, A = 1.0 },
                };
                var oitDepth = new RenderPassDepthStencilAttachment
                {
                    View = activeDepth.ViewPtr,
                    DepthLoadOp = LoadOp.Load,
                    DepthStoreOp = StoreOp.Store,
                    DepthClearValue = 1.0f,
                    DepthReadOnly = false,
                    StencilLoadOp = LoadOp.Load,
                    StencilStoreOp = StoreOp.Store,
                    StencilClearValue = 0,
                    StencilReadOnly = false,
                };
                var oitPassDesc = new RenderPassDescriptor
                {
                    ColorAttachmentCount = 2,
                    ColorAttachments = oitAttachments,
                    DepthStencilAttachment = &oitDepth,
                };
                RenderPassEncoder* oitPass = wgpu.CommandEncoderBeginRenderPass(encoder, &oitPassDesc);
                RenderPipeline* oitAccumPipe = sampleCount == 4 ? _oitAccumMsaa : _oitAccumSingle;
                wgpu.RenderPassEncoderSetPipeline(oitPass, oitAccumPipe);
                wgpu.RenderPassEncoderSetBindGroup(oitPass, 0, state.SurfaceSceneBindGroup, 0, null);
                wgpu.RenderPassEncoderSetBindGroup(oitPass, 1, _textureArrayBindGroup, 0, null);
                wgpu.RenderPassEncoderSetVertexBuffer(oitPass, 0, state.VertexBuffer!.BufferPtr, 0, state.VertexBuffer.Size);
                wgpu.RenderPassEncoderSetIndexBuffer(oitPass, state.IndexBuffer!.BufferPtr, IndexFormat.Uint32, 0, state.IndexBuffer.Size);

                for (int b = 0; b < batches.Count; b++)
                {
                    CompiledBatchInfo batch = batches[b];
                    if (!batch.TransparentOit)
                    {
                        continue;
                    }
                    uint dynOffset = (uint)b * BatchUniformStride;
                    wgpu.RenderPassEncoderSetBindGroup(oitPass, 2, state.BatchDrawBindGroup, 1, &dynOffset);
                    IssueIndexedDraw(wgpu, extendedApi, oitPass, state, batch, b);
                    indirectDrawCalls++;
                }

                wgpu.RenderPassEncoderEnd(oitPass);
                wgpu.RenderPassEncoderRelease(oitPass);

                // Fullscreen WBOIT Composite Resolve onto single-sample resolved ColorTexture
                var resolveColor = new RenderPassColorAttachment
                {
                    View = payload.ColorTexture.ViewPtr,
                    ResolveTarget = null,
                    LoadOp = LoadOp.Load,
                    StoreOp = StoreOp.Store,
                };
                var resolvePassDesc = new RenderPassDescriptor
                {
                    ColorAttachmentCount = 1,
                    ColorAttachments = &resolveColor,
                    DepthStencilAttachment = null,
                };
                RenderPassEncoder* resolvePass = wgpu.CommandEncoderBeginRenderPass(encoder, &resolvePassDesc);
                RenderPipeline* resolvePipe = sampleCount == 4 ? _oitCompositeMsaa : _oitCompositeSingle;
                wgpu.RenderPassEncoderSetPipeline(resolvePass, resolvePipe);
                wgpu.RenderPassEncoderSetBindGroup(resolvePass, 0, state.OitCompositeBindGroup, 0, null);
                wgpu.RenderPassEncoderDraw(resolvePass, 3, 1, 0, 0);
                wgpu.RenderPassEncoderEnd(resolvePass);
                wgpu.RenderPassEncoderRelease(resolvePass);

                // For single-sample targets, render wireframe & CAD feature edges crisp on top of resolved OIT
                if (!drawOverlayInMainPass && hasOverlayToDraw)
                {
                    RenderPassEncoder* overlayPass = BeginColorDepthPass(
                        wgpu,
                        encoder,
                        payload.ColorTexture,
                        null,
                        activeDepth,
                        clearColor: false,
                        payload.ClearColor,
                        clearDepth: false,
                        storeMsaaColor: false);
                    indirectDrawCalls += EncodeWireframeAndEdgePasses(
                        wgpu,
                        extendedApi,
                        overlayPass,
                        state,
                        batches,
                        payload,
                        sampleCount: 1u,
                        hasAnyWireframe,
                        hasAnyEdges,
                        hasAnyHighlighted);
                    wgpu.RenderPassEncoderEnd(overlayPass);
                    wgpu.RenderPassEncoderRelease(overlayPass);
                }
            }

            CommandBuffer* cmdBuffer = FinishCommandEncoder(wgpu, encoder, "CAD Viewport3D CommandBuffer");
            _pendingCommandBuffers.Add((nint)cmdBuffer);
            wgpu.CommandEncoderRelease(encoder);

            var metrics = new CadFrameMetrics(
                FrameNumber: compositor.FrameNumber,
                BatchCount: batches.Count,
                InstanceCount: payload.Instances.Count,
                MaterialCount: Math.Max(1, payload.Materials.Count),
                TextureLayerCount: _textureArrayPool?.AllocatedLayerCount ?? 0,
                VertexCount: state.UploadedVertexCount,
                IndexCount: state.UploadedIndexCount,
                FeatureEdgeCount: state.UploadedEdgeCount,
                IndirectDrawCallCount: indirectDrawCalls,
                UsedIndirectDraws: supportsIndirect,
                UsedHiZOcclusion: useHiZThisFrame,
                UsedOit: useOit,
                UsedSectionCap: stencilCapPlanes.Count > 0,
                ActiveClippingPlaneCount: CountEnabledClippingPlanes(payload.ClippingPlanes),
                GeometryUploadBytes: geometryUploadBytes,
                InstanceUploadBytes: instanceUploadBytes,
                MaterialUploadBytes: materialUploadBytes,
                CullingStatistics: default);

            if (payload.EnableCullingReadback)
            {
                _pendingReadbacks.Add(new PendingReadback
                {
                    State = state,
                    BaseMetrics = metrics,
                    Target = payload.MetricsTarget,
                });
            }
            else
            {
                LastFrameMetrics = metrics;
                if (payload.MetricsTarget != null)
                {
                    payload.MetricsTarget.LastFrameMetrics = metrics;
                }
            }

            cmd.PointBufferOffset = 0;
            cmd.PointBufferCount = 0;
        }

        public void EndFrame(Compositor compositor)
        {
            if (_pendingCommandBuffers.Count == 0 || _context == null || _context.IsDisposed)
            {
                return;
            }

            IWebGpuApi wgpu = _context.Api;
            int count = _pendingCommandBuffers.Count;
            CommandBuffer** buffers = stackalloc CommandBuffer*[count];
            for (int i = 0; i < count; i++)
            {
                buffers[i] = (CommandBuffer*)_pendingCommandBuffers[i];
            }

            _context.Submit((uint)count, buffers);

            for (int i = 0; i < count; i++)
            {
                wgpu.CommandBufferRelease((CommandBuffer*)_pendingCommandBuffers[i]);
            }
            _pendingCommandBuffers.Clear();

            if (_pendingReadbacks.Count > 0)
            {
                for (int i = 0; i < _pendingReadbacks.Count; i++)
                {
                    PendingReadback pending = _pendingReadbacks[i];
                    CadCullingStatistics stats = ReadBackCullStats(pending.State);
                    CadFrameMetrics finalized = pending.BaseMetrics with { CullingStatistics = stats };
                    LastFrameMetrics = finalized;
                    if (pending.Target != null)
                    {
                        pending.Target.LastFrameMetrics = finalized;
                    }
                }
                _pendingReadbacks.Clear();
            }
        }

        public void Render(
            Compositor compositor,
            void* renderPassEncoder,
            bool isOffscreen,
            in Compositor.CompositorDrawCall dc)
        {
            // All CAD passes execute offscreen in Compile/EndFrame and present via DrawTexture.
        }

        private CadCullingStatistics ReadBackCullStats(CadViewportGpuState state)
        {
            if (_context == null || _context.IsDisposed)
            {
                return default;
            }

            uint size = (uint)Unsafe.SizeOf<GpuCadCullStats>();
            var mapTask = _context.Api.BufferMapAsyncTask(
                state.CullStatsReadbackBuffer.BufferPtr,
                MapMode.Read,
                0,
                size);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!mapTask.IsCompleted && sw.ElapsedMilliseconds < 15_000)
            {
                _context.PollDevice(wait: false);
                System.Threading.Thread.Sleep(1);
            }

            if (!mapTask.IsCompleted || mapTask.GetAwaiter().GetResult() != BufferMapAsyncStatus.Success)
            {
                return default;
            }

            try
            {
                void* mapped = _context.Api.BufferGetConstMappedRange(
                    state.CullStatsReadbackBuffer.BufferPtr,
                    0,
                    size);
                if (mapped == null)
                {
                    return default;
                }
                GpuCadCullStats raw = *(GpuCadCullStats*)mapped;
                return raw.ToStatistics();
            }
            finally
            {
                _context.Api.BufferUnmap(state.CullStatsReadbackBuffer.BufferPtr);
            }
        }

        private int EncodeSortedAlphaPass(
            IWebGpuApi wgpu,
            IWebGpuRenderPassExtendedApi? extendedApi,
            RenderPassEncoder* pass,
            CadViewportGpuState state,
            List<CompiledBatchInfo> batches,
            uint sampleCount)
        {
            int draws = 0;
            RenderPipeline* transPipe = sampleCount == 4 ? _alphaBlendMsaa : _alphaBlendSingle;
            wgpu.RenderPassEncoderSetPipeline(pass, transPipe);
            wgpu.RenderPassEncoderSetBindGroup(pass, 0, state.SurfaceSceneBindGroup, 0, null);
            wgpu.RenderPassEncoderSetBindGroup(pass, 1, _textureArrayBindGroup, 0, null);
            wgpu.RenderPassEncoderSetVertexBuffer(pass, 0, state.VertexBuffer!.BufferPtr, 0, state.VertexBuffer.Size);
            wgpu.RenderPassEncoderSetIndexBuffer(pass, state.IndexBuffer!.BufferPtr, IndexFormat.Uint32, 0, state.IndexBuffer.Size);

            for (int b = 0; b < batches.Count; b++)
            {
                CompiledBatchInfo batch = batches[b];
                if (!batch.TransparentOit)
                {
                    continue;
                }
                uint dynOffset = (uint)b * BatchUniformStride;
                wgpu.RenderPassEncoderSetBindGroup(pass, 2, state.BatchDrawBindGroup, 1, &dynOffset);
                IssueIndexedDraw(wgpu, extendedApi, pass, state, batch, b);
                draws++;
            }
            return draws;
        }

        private int EncodeWireframeAndEdgePasses(
            IWebGpuApi wgpu,
            IWebGpuRenderPassExtendedApi? extendedApi,
            RenderPassEncoder* pass,
            CadViewportGpuState state,
            List<CompiledBatchInfo> batches,
            CadViewportPayload payload,
            uint sampleCount,
            bool hasAnyWireframe,
            bool hasAnyEdges,
            bool hasAnyHighlighted)
        {
            int draws = 0;

            if (hasAnyWireframe)
            {
                RenderPipeline* wirePipe = sampleCount == 4 ? _wireframeMsaa : _wireframeSingle;
                wgpu.RenderPassEncoderSetPipeline(pass, wirePipe);
                wgpu.RenderPassEncoderSetBindGroup(pass, 0, state.WireframeBindGroup, 0, null);
                for (int b = 0; b < batches.Count; b++)
                {
                    uint dynOffset = (uint)b * BatchUniformStride;
                    wgpu.RenderPassEncoderSetBindGroup(pass, 1, state.BatchDrawBindGroup, 1, &dynOffset);
                    IssueWireframeDraw(wgpu, extendedApi, pass, state, batches[b], b);
                    draws++;
                }
            }

            if (hasAnyEdges)
            {
                CadEdgeHighlightStyle edgeStyle = payload.EdgeHighlightStyle;
                CadEdgeDisplayFlags visibleFlags = edgeStyle.Display &
                    (CadEdgeDisplayFlags.Boundary | CadEdgeDisplayFlags.Crease |
                     CadEdgeDisplayFlags.Silhouette | CadEdgeDisplayFlags.SubPartSeam);
                bool drawVisibleEdges = visibleFlags != CadEdgeDisplayFlags.None;
                bool drawOccludedEdges = drawVisibleEdges && edgeStyle.Display.HasFlag(CadEdgeDisplayFlags.Occluded);
                bool drawSelectionHighlight = hasAnyHighlighted && edgeStyle.Display.HasFlag(CadEdgeDisplayFlags.SelectionHighlight);

                if (drawVisibleEdges)
                {
                    RenderPipeline* edgePipe = sampleCount == 4 ? _edgeVisibleMsaa : _edgeVisibleSingle;
                    wgpu.RenderPassEncoderSetPipeline(pass, edgePipe);
                    wgpu.RenderPassEncoderSetBindGroup(pass, 0, state.EdgeBindGroup, 0, null);
                    for (int b = 0; b < batches.Count; b++)
                    {
                        if (batches[b].EdgeCount == 0) continue;
                        uint dynOffset = (uint)b * BatchUniformStride;
                        wgpu.RenderPassEncoderSetBindGroup(pass, 1, state.BatchDrawBindGroup, 1, &dynOffset);
                        IssueEdgeDraw(wgpu, extendedApi, pass, state, batches[b], b, edgeStyle.JitterAmount > 0f);
                        draws++;
                    }
                }

                if (drawOccludedEdges)
                {
                    RenderPipeline* occPipe = sampleCount == 4 ? _edgeOccludedMsaa : _edgeOccludedSingle;
                    wgpu.RenderPassEncoderSetPipeline(pass, occPipe);
                    wgpu.RenderPassEncoderSetBindGroup(pass, 0, state.EdgeBindGroup, 0, null);
                    for (int b = 0; b < batches.Count; b++)
                    {
                        if (batches[b].EdgeCount == 0) continue;
                        uint dynOffset = (uint)b * BatchUniformStride;
                        wgpu.RenderPassEncoderSetBindGroup(pass, 1, state.BatchDrawBindGroup, 1, &dynOffset);
                        IssueEdgeDraw(wgpu, extendedApi, pass, state, batches[b], b, edgeStyle.JitterAmount > 0f);
                        draws++;
                    }
                }

                if (drawSelectionHighlight)
                {
                    RenderPipeline* hlPipe = edgeStyle.HighlightXRay
                        ? (sampleCount == 4 ? _edgeHighlightXRayMsaa : _edgeHighlightXRaySingle)
                        : (sampleCount == 4 ? _edgeHighlightMsaa : _edgeHighlightSingle);
                    wgpu.RenderPassEncoderSetPipeline(pass, hlPipe);
                    wgpu.RenderPassEncoderSetBindGroup(pass, 0, state.EdgeBindGroup, 0, null);
                    for (int b = 0; b < batches.Count; b++)
                    {
                        if (batches[b].EdgeCount == 0) continue;
                        uint dynOffset = (uint)b * BatchUniformStride;
                        wgpu.RenderPassEncoderSetBindGroup(pass, 1, state.BatchDrawBindGroup, 1, &dynOffset);
                        IssueEdgeDraw(wgpu, extendedApi, pass, state, batches[b], b, edgeStyle.JitterAmount > 0f);
                        draws++;
                    }
                }
            }

            return draws;
        }

        private static void IssueIndexedDraw(
            IWebGpuApi wgpu,
            IWebGpuRenderPassExtendedApi? extendedApi,
            RenderPassEncoder* pass,
            CadViewportGpuState state,
            CompiledBatchInfo batch,
            int batchIndex)
        {
            if (extendedApi != null)
            {
                extendedApi.RenderPassEncoderDrawIndexedIndirect(
                    pass,
                    state.IndexedIndirectBuffer!.BufferPtr,
                    (ulong)batchIndex * (ulong)Unsafe.SizeOf<GpuCadDrawIndexedIndirect>());
            }
            else
            {
                wgpu.RenderPassEncoderDrawIndexed(
                    pass,
                    batch.IndexCount,
                    batch.InstanceCapacity,
                    batch.FirstIndex,
                    batch.BaseVertex,
                    0);
            }
        }

        private static void IssueWireframeDraw(
            IWebGpuApi wgpu,
            IWebGpuRenderPassExtendedApi? extendedApi,
            RenderPassEncoder* pass,
            CadViewportGpuState state,
            CompiledBatchInfo batch,
            int batchIndex)
        {
            if (extendedApi != null)
            {
                extendedApi.RenderPassEncoderDrawIndirect(
                    pass,
                    state.WireframeIndirectBuffer!.BufferPtr,
                    (ulong)batchIndex * (ulong)Unsafe.SizeOf<GpuCadDrawIndirect>());
            }
            else
            {
                wgpu.RenderPassEncoderDraw(pass, batch.IndexCount, batch.InstanceCapacity, 0, 0);
            }
        }

        private static void IssueEdgeDraw(
            IWebGpuApi wgpu,
            IWebGpuRenderPassExtendedApi? extendedApi,
            RenderPassEncoder* pass,
            CadViewportGpuState state,
            CompiledBatchInfo batch,
            int batchIndex,
            bool jitter)
        {
            if (extendedApi != null)
            {
                extendedApi.RenderPassEncoderDrawIndirect(
                    pass,
                    state.EdgeIndirectBuffer!.BufferPtr,
                    (ulong)batchIndex * (ulong)Unsafe.SizeOf<GpuCadDrawIndirect>());
            }
            else
            {
                uint vertsPerEdge = jitter ? 18u : 6u;
                wgpu.RenderPassEncoderDraw(pass, batch.EdgeCount * vertsPerEdge, batch.InstanceCapacity, 0, 0);
            }
        }

        private void EncodeComputeCull(
            IWebGpuApi wgpu,
            CommandEncoder* encoder,
            CadViewportGpuState state,
            int batchCount,
            int instanceCount)
        {
            var cpDesc = new ComputePassDescriptor();
            ComputePassEncoder* pass = wgpu.CommandEncoderBeginComputePass(encoder, &cpDesc);

            wgpu.ComputePassEncoderSetPipeline(pass, _resetIndirectPipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, state.CullBindGroup, 0, null);
            uint resetGroups = (uint)((Math.Max(batchCount, 1) + 63) / 64);
            wgpu.ComputePassEncoderDispatchWorkgroups(pass, resetGroups, 1, 1);

            wgpu.ComputePassEncoderSetPipeline(pass, _cullInstancesPipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, state.CullBindGroup, 0, null);
            uint cullGroups = (uint)((Math.Max(instanceCount, 1) + 63) / 64);
            wgpu.ComputePassEncoderDispatchWorkgroups(pass, cullGroups, 1, 1);

            wgpu.ComputePassEncoderEnd(pass);
            wgpu.ComputePassEncoderRelease(pass);
        }

        private void EncodeHiZPyramidBuild(
            IWebGpuApi wgpu,
            Device* device,
            CommandEncoder* encoder,
            CadViewportGpuState state,
            uint depthWidth,
            uint depthHeight,
            uint sampleCount)
        {
            uint mipCount = state.HiZMipCount;
            if (mipCount == 0 || state.HiZTexture == null || state.DepthOnlyView == null)
            {
                return;
            }

            // Populate all mip level params in one aligned write
            Span<byte> paramBytes = stackalloc byte[(int)(mipCount * BatchUniformStride)];
            paramBytes.Clear();
            uint prevW = depthWidth;
            uint prevH = depthHeight;
            for (uint m = 0; m < mipCount; m++)
            {
                uint dstW = Math.Max(1u, state.HiZWidth >> (int)m);
                uint dstH = Math.Max(1u, state.HiZHeight >> (int)m);
                var p = new GpuCadHiZLevelParams
                {
                    SrcWidth = prevW,
                    SrcHeight = prevH,
                    DstWidth = dstW,
                    DstHeight = dstH,
                    SampleCount = sampleCount,
                };
                MemoryMarshal.Write(paramBytes.Slice((int)(m * BatchUniformStride), Unsafe.SizeOf<GpuCadHiZLevelParams>()), in p);
                prevW = dstW;
                prevH = dstH;
            }
            state.HiZLevelParamsBuffer.WriteBytes(paramBytes);

            // Dispatch mip 0 (copy/max-reduce from depth buffer) then mip 1..N-1.
            // Each level runs in its own compute pass so storage writes transition cleanly
            // to sampled reads for the next mip and BindGroups stay alive across End().
            for (uint m = 0; m < mipCount; m++)
            {
                uint dstW = Math.Max(1u, state.HiZWidth >> (int)m);
                uint dstH = Math.Max(1u, state.HiZHeight >> (int)m);

                var dstEntries = stackalloc BindGroupEntry[2];
                dstEntries[0] = new BindGroupEntry
                {
                    Binding = 0,
                    Buffer = state.HiZLevelParamsBuffer.BufferPtr,
                    Offset = 0,
                    Size = (uint)Unsafe.SizeOf<GpuCadHiZLevelParams>(),
                };
                dstEntries[1] = new BindGroupEntry
                {
                    Binding = 1,
                    TextureView = (TextureView*)state.HiZMipViews[m],
                };
                var dstBgDesc = new BindGroupDescriptor
                {
                    Layout = _hizDstLayout,
                    EntryCount = 2,
                    Entries = dstEntries,
                };
                BindGroup* dstBg = wgpu.DeviceCreateBindGroup(device, &dstBgDesc);

                BindGroupEntry srcEntry;
                BindGroupLayout* srcLayout;
                ComputePipeline* pipe;
                if (m == 0)
                {
                    if (sampleCount > 1)
                    {
                        srcEntry = new BindGroupEntry { Binding = 1, TextureView = state.DepthOnlyView };
                        srcLayout = _hizSrcDepthMsaaLayout;
                        pipe = _hizCopyDepthMsaaPipeline;
                    }
                    else
                    {
                        srcEntry = new BindGroupEntry { Binding = 0, TextureView = state.DepthOnlyView };
                        srcLayout = _hizSrcDepth2DLayout;
                        pipe = _hizCopyDepthPipeline;
                    }
                }
                else
                {
                    srcEntry = new BindGroupEntry { Binding = 2, TextureView = (TextureView*)state.HiZMipViews[m - 1] };
                    srcLayout = _hizSrcMipLayout;
                    pipe = _hizDownsamplePipeline;
                }

                var srcBgDesc = new BindGroupDescriptor
                {
                    Layout = srcLayout,
                    EntryCount = 1,
                    Entries = &srcEntry,
                };
                BindGroup* srcBg = wgpu.DeviceCreateBindGroup(device, &srcBgDesc);

                var cpDesc = new ComputePassDescriptor();
                ComputePassEncoder* pass = wgpu.CommandEncoderBeginComputePass(encoder, &cpDesc);
                uint dynOffset = m * BatchUniformStride;
                wgpu.ComputePassEncoderSetPipeline(pass, pipe);
                wgpu.ComputePassEncoderSetBindGroup(pass, 0, dstBg, 1, &dynOffset);
                wgpu.ComputePassEncoderSetBindGroup(pass, 1, srcBg, 0, null);
                wgpu.ComputePassEncoderDispatchWorkgroups(pass, (dstW + 7u) / 8u, (dstH + 7u) / 8u, 1u);
                wgpu.ComputePassEncoderEnd(pass);
                wgpu.ComputePassEncoderRelease(pass);

                wgpu.BindGroupRelease(dstBg);
                wgpu.BindGroupRelease(srcBg);
            }
        }

        private GpuTexture EnsureDepthWithBinding(
            CadViewportGpuState state,
            CadViewportPayload payload,
            uint width,
            uint height,
            uint sampleCount)
        {
            GpuTexture? depth = payload.DepthTexture;
            if (depth == null ||
                depth.IsDisposed ||
                depth.Width != width ||
                depth.Height != height ||
                depth.SampleCount != sampleCount ||
                depth.Format != TextureFormat.Depth24PlusStencil8 ||
                !depth.Usage.HasFlag(TextureUsage.TextureBinding))
            {
                if (state.OwnedDepthTexture == null ||
                    state.OwnedDepthTexture.Width != width ||
                    state.OwnedDepthTexture.Height != height ||
                    state.OwnedDepthTexture.SampleCount != sampleCount)
                {
                    state.ReleaseDepthViews();
                    state.OwnedDepthTexture = new GpuTexture(
                        _context!,
                        width,
                        height,
                        TextureFormat.Depth24PlusStencil8,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                        "CAD Viewport3D DepthStencil",
                        sampleCount: sampleCount);
                }
                depth = state.OwnedDepthTexture;
            }

            if (state.DepthOnlyView == null ||
                !ReferenceEquals(state.CachedDepthSource, depth) ||
                state.CachedDepthSourceViewGen != depth.ViewGeneration)
            {
                if (state.DepthOnlyView != null)
                {
                    _context!.Api.TextureViewRelease(state.DepthOnlyView);
                    state.DepthOnlyView = null;
                }
                var depthViewDesc = new TextureViewDescriptor
                {
                    Format = TextureFormat.Depth24Plus,
                    Dimension = TextureViewDimension.Dimension2D,
                    BaseMipLevel = 0,
                    MipLevelCount = 1,
                    BaseArrayLayer = 0,
                    ArrayLayerCount = 1,
                    Aspect = TextureAspect.DepthOnly,
                };
                state.DepthOnlyView = _context!.Api.TextureCreateView(depth.TexturePtr, &depthViewDesc);
                state.CachedDepthSource = depth;
                state.CachedDepthSourceViewGen = depth.ViewGeneration;
            }

            return depth;
        }

        private void EnsureHiZPyramid(CadViewportGpuState state, uint width, uint height)
        {
            uint targetW = Math.Max(1u, width);
            uint targetH = Math.Max(1u, height);
            uint mipCount = Math.Min(MaxHiZMipLevels, 1u + (uint)BitOperationsLog2(Math.Max(targetW, targetH)));

            if (state.HiZTexture != null &&
                state.HiZWidth == targetW &&
                state.HiZHeight == targetH &&
                state.HiZMipCount == mipCount)
            {
                return;
            }

            state.ReleaseHiZ();
            state.HiZTexture = new GpuTexture(
                _context!,
                targetW,
                targetH,
                TextureFormat.R32float,
                TextureUsage.TextureBinding | TextureUsage.StorageBinding,
                "CAD Viewport3D Hi-Z Pyramid",
                sampleCount: 1,
                alphaMode: GpuTextureAlphaMode.Straight,
                depthOrArrayLayers: 1,
                mipLevelCount: mipCount);

            var fullDesc = new TextureViewDescriptor
            {
                Format = TextureFormat.R32float,
                Dimension = TextureViewDimension.Dimension2D,
                BaseMipLevel = 0,
                MipLevelCount = mipCount,
                BaseArrayLayer = 0,
                ArrayLayerCount = 1,
                Aspect = TextureAspect.All,
            };
            state.HiZFullView = _context!.Api.TextureCreateView(state.HiZTexture.TexturePtr, &fullDesc);

            state.HiZMipViews = new nint[mipCount];
            for (uint m = 0; m < mipCount; m++)
            {
                var mipDesc = new TextureViewDescriptor
                {
                    Format = TextureFormat.R32float,
                    Dimension = TextureViewDimension.Dimension2D,
                    BaseMipLevel = m,
                    MipLevelCount = 1,
                    BaseArrayLayer = 0,
                    ArrayLayerCount = 1,
                    Aspect = TextureAspect.All,
                };
                state.HiZMipViews[m] = (nint)_context.Api.TextureCreateView(state.HiZTexture.TexturePtr, &mipDesc);
            }

            state.HiZWidth = targetW;
            state.HiZHeight = targetH;
            state.HiZMipCount = mipCount;
            state.HasValidHiZ = false;
            state.BindGroupGeneration = -1;
        }

        private void EnsureOitTargets(CadViewportGpuState state, uint width, uint height, uint sampleCount)
        {
            if (state.OitAccumTexture != null &&
                state.OitWidth == width &&
                state.OitHeight == height &&
                state.OitSampleCount == sampleCount)
            {
                return;
            }

            state.ReleaseOitTargets();
            state.OitAccumTexture = new GpuTexture(
                _context!,
                width,
                height,
                TextureFormat.Rgba16float,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "CAD WBOIT Accum",
                sampleCount: sampleCount);
            state.OitRevealTexture = new GpuTexture(
                _context!,
                width,
                height,
                TextureFormat.R16float,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "CAD WBOIT Revealage",
                sampleCount: sampleCount);
            state.OitWidth = width;
            state.OitHeight = height;
            state.OitSampleCount = sampleCount;
            state.OitBindGroupGeneration = -1;
        }

        private ulong UploadMegaGeometryIfNeeded(
            CadViewportGpuState state,
            CadViewportPayload payload,
            out int[] meshVertexOffsets,
            out int[] meshIndexOffsets,
            out int[] meshEdgeOffsets)
        {
            int meshCount = payload.Meshes.Count;
            meshVertexOffsets = new int[meshCount];
            meshIndexOffsets = new int[meshCount];
            meshEdgeOffsets = new int[meshCount];

            int totalVertices = 0;
            int totalIndices = 0;
            int totalEdges = 0;
            for (int i = 0; i < meshCount; i++)
            {
                CadMeshData mesh = payload.Meshes[i];
                meshVertexOffsets[i] = totalVertices;
                meshIndexOffsets[i] = totalIndices;
                meshEdgeOffsets[i] = totalEdges;
                totalVertices = checked(totalVertices + mesh.Vertices.Length);
                totalIndices = checked(totalIndices + mesh.Indices.Length);
                totalEdges = checked(totalEdges + mesh.FeatureEdges.Length);
            }

            bool reuse = payload.SceneGeneration != 0 &&
                state.UploadedGeometryGeneration == payload.SceneGeneration &&
                state.UploadedVertexCount == totalVertices &&
                state.UploadedIndexCount == totalIndices &&
                state.UploadedEdgeCount == totalEdges &&
                state.VertexBuffer != null &&
                state.IndexBuffer != null &&
                state.EdgeBuffer != null;

            if (reuse)
            {
                return 0UL;
            }

            int allocVertices = Math.Max(1, totalVertices);
            int allocIndices = Math.Max(1, totalIndices);
            int allocEdges = Math.Max(1, totalEdges);

            uint vertexBytes = checked((uint)allocVertices * (uint)Unsafe.SizeOf<GpuCadVertex>());
            uint indexBytes = checked((uint)allocIndices * sizeof(uint));
            uint edgeBytes = checked((uint)allocEdges * (uint)Unsafe.SizeOf<GpuCadFeatureEdge>());

            EnsureBuffer(ref state.VertexBuffer, vertexBytes, BufferUsage.Vertex | BufferUsage.Storage | BufferUsage.CopyDst, "CAD Mega Vertex Buffer", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.IndexBuffer, indexBytes, BufferUsage.Index | BufferUsage.Storage | BufferUsage.CopyDst, "CAD Mega Index Buffer", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.EdgeBuffer, edgeBytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Mega Feature Edge Buffer", ref state.BindGroupGeneration);

            var allVertices = new GpuCadVertex[allocVertices];
            var allIndices = new uint[allocIndices];
            var allEdges = new GpuCadFeatureEdge[allocEdges];

            for (int i = 0; i < meshCount; i++)
            {
                CadMeshData mesh = payload.Meshes[i];
                if (mesh.Vertices.Length > 0)
                {
                    mesh.Vertices.CopyTo(allVertices, meshVertexOffsets[i]);
                }
                if (mesh.Indices.Length > 0)
                {
                    mesh.Indices.CopyTo(allIndices, meshIndexOffsets[i]);
                }
                if (mesh.FeatureEdges.Length > 0)
                {
                    mesh.FeatureEdges.CopyTo(allEdges, meshEdgeOffsets[i]);
                }
            }

            state.VertexBuffer!.Write(allVertices);
            state.IndexBuffer!.Write(allIndices);
            state.EdgeBuffer!.Write(allEdges);

            state.UploadedGeometryGeneration = payload.SceneGeneration;
            state.UploadedVertexCount = totalVertices;
            state.UploadedIndexCount = totalIndices;
            state.UploadedEdgeCount = totalEdges;
            return (ulong)vertexBytes + indexBytes + edgeBytes;
        }

        private ulong UploadMaterials(
            CadViewportGpuState state,
            CadViewportPayload payload,
            out bool[] doubleSided,
            out bool[] transparent)
        {
            int matCount = Math.Max(1, payload.Materials.Count);
            doubleSided = new bool[matCount];
            transparent = new bool[matCount];
            var gpuMaterials = new GpuCadPbrMaterial[matCount];

            if (payload.Materials.Count == 0)
            {
                gpuMaterials[0] = CreateDefaultGpuMaterial();
            }
            else
            {
                for (int i = 0; i < payload.Materials.Count; i++)
                {
                    CadPbrMaterialData m = payload.Materials[i];
                    int baseLayer = _textureArrayPool!.AcquireLayer(m.BaseColorTexture);
                    int mrLayer = _textureArrayPool.AcquireLayer(m.MetallicRoughnessTexture);
                    int normLayer = _textureArrayPool.AcquireLayer(m.NormalTexture);
                    int occLayer = _textureArrayPool.AcquireLayer(m.OcclusionTexture);
                    int emLayer = _textureArrayPool.AcquireLayer(m.EmissiveTexture);

                    int flags = 0;
                    if (m.DoubleSided) flags |= 1;
                    if (m.Unlit) flags |= 2;
                    if (m.BaseColorTexture?.IsSrgb == true) flags |= 4;
                    float wrappedOccRot = MathF.IEEERemainder(m.OcclusionUvTransform.RotationRadians, 2.0f * MathF.PI);
                    short packedOccRot = (short)Math.Clamp((int)MathF.Round(wrappedOccRot * (32767.0f / MathF.PI)), short.MinValue, short.MaxValue);
                    flags |= ((int)packedOccRot) << 16;

                    int uvSets =
                        ((m.BaseColorUvTransform.TexCoordIndex & 1) << 0) |
                        ((m.MetallicRoughnessUvTransform.TexCoordIndex & 1) << 2) |
                        ((m.NormalUvTransform.TexCoordIndex & 1) << 4) |
                        ((m.OcclusionUvTransform.TexCoordIndex & 1) << 6) |
                        ((m.EmissiveUvTransform.TexCoordIndex & 1) << 8);

                    gpuMaterials[i] = new GpuCadPbrMaterial
                    {
                        BaseColorFactor = m.BaseColorFactor,
                        EmissiveFactorStrength = new Vector4(m.EmissiveFactor, m.EmissiveStrength),
                        PbrParams = new Vector4(
                            Math.Clamp(m.MetallicFactor, 0f, 1f),
                            Math.Clamp(m.RoughnessFactor, 0.04f, 1f),
                            m.NormalScale,
                            Math.Clamp(m.OcclusionStrength, 0f, 1f)),
                        ExtraParams = new Vector4(
                            Math.Clamp(m.AlphaCutoff, 0f, 1f),
                            Math.Max(m.Ior, 1.0f),
                            Math.Clamp(m.ClearcoatFactor, 0f, 1f),
                            Math.Clamp(m.ClearcoatRoughness, 0.04f, 1f)),
                        BaseColorLayer = baseLayer,
                        MetallicRoughnessLayer = mrLayer,
                        NormalLayer = normLayer,
                        OcclusionLayer = occLayer,
                        EmissiveLayer = emLayer,
                        AlphaMode = (int)m.AlphaMode,
                        MaterialFlags = flags,
                        TexCoordSets = uvSets,
                        BaseColorUvTransform = PackUvTransform(m.BaseColorUvTransform),
                        MetallicRoughnessUvTransform = PackUvTransform(m.MetallicRoughnessUvTransform),
                        NormalUvTransform = PackUvTransform(m.NormalUvTransform),
                        OcclusionUvTransform = PackUvTransform(m.OcclusionUvTransform),
                        EmissiveUvTransform = PackUvTransform(m.EmissiveUvTransform),
                        UvRotations = new Vector4(
                            m.BaseColorUvTransform.RotationRadians,
                            m.MetallicRoughnessUvTransform.RotationRadians,
                            m.NormalUvTransform.RotationRadians,
                            m.EmissiveUvTransform.RotationRadians),
                    };

                    doubleSided[i] = m.DoubleSided;
                    transparent[i] = m.IsTransparent;
                }
            }

            uint matBytes = checked((uint)matCount * (uint)Unsafe.SizeOf<GpuCadPbrMaterial>());
            EnsureBuffer(ref state.MaterialBuffer, matBytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Bindless Materials", ref state.BindGroupGeneration);
            state.MaterialBuffer!.Write(gpuMaterials);
            return matBytes;
        }

        private void UploadLights(CadViewportGpuState state, CadViewportPayload payload)
        {
            int count = Math.Min(payload.Lights.Count, 16);
            int alloc = Math.Max(1, count);
            var gpuLights = new GpuCadLight[alloc];
            for (int i = 0; i < count; i++)
            {
                gpuLights[i] = payload.Lights[i].ToGpu();
            }
            uint bytes = checked((uint)alloc * (uint)Unsafe.SizeOf<GpuCadLight>());
            EnsureBuffer(ref state.LightBuffer, bytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Lights", ref state.BindGroupGeneration);
            state.LightBuffer!.Write(gpuLights);
        }

        private void BuildBatchesAndUploadInstances(
            CadViewportGpuState state,
            CadViewportPayload payload,
            int[] meshVertexOffsets,
            int[] meshIndexOffsets,
            int[] meshEdgeOffsets,
            bool[] materialDoubleSided,
            bool[] materialTransparent,
            bool anyBackfaceHatch,
            out List<CompiledBatchInfo> batches,
            out bool hasOpaqueBatches,
            out bool hasTransparentBatches,
            out bool hasOccluderBatches,
            out bool hasAnyEdges,
            out bool hasAnyWireframe,
            out bool hasAnyHighlighted,
            out Vector3 sceneBoundsCenter,
            out float sceneBoundsRadius,
            out ulong instanceUploadBytes)
        {
            batches = new List<CompiledBatchInfo>();
            var batchLookup = new Dictionary<BatchKey, int>();

            int instanceCount = payload.Instances.Count;
            var gpuInstances = new GpuCadInstance[instanceCount];

            hasOpaqueBatches = false;
            hasTransparentBatches = false;
            hasOccluderBatches = false;
            hasAnyEdges = false;
            hasAnyWireframe = payload.WireframeStyle.Enabled;
            hasAnyHighlighted = false;

            Vector3 sceneMin = new(float.PositiveInfinity);
            Vector3 sceneMax = new(float.NegativeInfinity);

            // When SortedAlpha transparency is selected (WBOIT disabled), order instances back-to-front
            // by camera view-space depth so standard SrcAlpha/OneMinusSrcAlpha blending composites accurately.
            bool sortTransparent = payload.TransparencyMode == CadTransparencyMode.SortedAlpha;
            int[] orderedIndices = new int[instanceCount];
            for (int i = 0; i < instanceCount; i++)
            {
                orderedIndices[i] = i;
            }
            if (sortTransparent && instanceCount > 1)
            {
                float[] depths = new float[instanceCount];
                for (int i = 0; i < instanceCount; i++)
                {
                    CadInstanceData inst = payload.Instances[i];
                    int mIdx = Math.Clamp(inst.MeshIndex, 0, payload.Meshes.Count - 1);
                    CadMeshData mesh = payload.Meshes[mIdx];
                    Vector3 localCenter = (mesh.LocalBoundsMin + mesh.LocalBoundsMax) * 0.5f;
                    Vector3 worldCenter = Vector3.Transform(localCenter, inst.ModelTransform);
                    Vector3 viewPos = Vector3.Transform(worldCenter, payload.View);
                    depths[i] = viewPos.Z; // right-handed view space: more negative Z is farther away
                }
                Array.Sort(orderedIndices, (a, b) => depths[a].CompareTo(depths[b]));
            }

            for (int outIdx = 0; outIdx < instanceCount; outIdx++)
            {
                CadInstanceData inst = payload.Instances[orderedIndices[outIdx]];
                int meshIdx = Math.Clamp(inst.MeshIndex, 0, payload.Meshes.Count - 1);
                int matIdx = payload.Materials.Count > 0
                    ? Math.Clamp(inst.MaterialIndex, 0, payload.Materials.Count - 1)
                    : 0;
                CadMeshData mesh = payload.Meshes[meshIdx];

                bool isTransparent = materialTransparent[matIdx] ||
                    inst.Flags.HasFlag(CadInstanceFlags.TransparentOit) ||
                    inst.TintColor.W < 0.999f;
                bool isDoubleSided = mesh.DoubleSided ||
                    materialDoubleSided[matIdx] ||
                    isTransparent ||
                    (anyBackfaceHatch && !inst.Flags.HasFlag(CadInstanceFlags.ClipExempt));

                int batchIndex;
                if (sortTransparent && isTransparent)
                {
                    // Keep each SortedAlpha transparent instance in its own depth-ordered batch so
                    // parallel GPU compute compaction never permutes back-to-front blending order.
                    batchIndex = batches.Count;
                    batches.Add(new CompiledBatchInfo
                    {
                        MeshIndex = meshIdx,
                        DoubleSided = isDoubleSided,
                        TransparentOit = true,
                        CastSectionCap = mesh.CastSectionCap,
                        FirstIndex = (uint)meshIndexOffsets[meshIdx],
                        IndexCount = (uint)mesh.Indices.Length,
                        BaseVertex = meshVertexOffsets[meshIdx],
                        EdgeOffset = (uint)meshEdgeOffsets[meshIdx],
                        EdgeCount = (uint)mesh.FeatureEdges.Length,
                    });
                }
                else
                {
                    var key = new BatchKey(meshIdx, isDoubleSided, isTransparent);
                    if (!batchLookup.TryGetValue(key, out batchIndex))
                    {
                        batchIndex = batches.Count;
                        batchLookup[key] = batchIndex;
                        batches.Add(new CompiledBatchInfo
                        {
                            MeshIndex = meshIdx,
                            DoubleSided = isDoubleSided,
                            TransparentOit = isTransparent,
                            CastSectionCap = mesh.CastSectionCap,
                            FirstIndex = (uint)meshIndexOffsets[meshIdx],
                            IndexCount = (uint)mesh.Indices.Length,
                            BaseVertex = meshVertexOffsets[meshIdx],
                            EdgeOffset = (uint)meshEdgeOffsets[meshIdx],
                            EdgeCount = (uint)mesh.FeatureEdges.Length,
                        });
                    }
                }

                CompiledBatchInfo batch = batches[batchIndex];
                batch.InstanceCapacity++;
                if (inst.Flags.HasFlag(CadInstanceFlags.Occluder))
                {
                    batch.HasOccluders = true;
                    hasOccluderBatches = true;
                }
                if (isTransparent) hasTransparentBatches = true;
                else hasOpaqueBatches = true;

                if (mesh.FeatureEdges.Length > 0) hasAnyEdges = true;
                if (inst.Flags.HasFlag(CadInstanceFlags.WireframeOverlay)) hasAnyWireframe = true;
                if (inst.Flags.HasFlag(CadInstanceFlags.Selected) || inst.Flags.HasFlag(CadInstanceFlags.Hovered))
                {
                    hasAnyHighlighted = true;
                }

                CadGeometryProcessor.TransformBounds(
                    mesh.LocalBoundsMin,
                    mesh.LocalBoundsMax,
                    inst.ModelTransform,
                    out Vector3 worldCenter,
                    out Vector3 worldExtent,
                    out float worldRadius);

                sceneMin = Vector3.Min(sceneMin, worldCenter - worldExtent);
                sceneMax = Vector3.Max(sceneMax, worldCenter + worldExtent);

                Matrix4x4 normalTransform = Matrix4x4.Identity;
                if (Matrix4x4.Invert(inst.ModelTransform, out Matrix4x4 invModel))
                {
                    normalTransform = Matrix4x4.Transpose(invModel);
                }

                CadInstanceFlags effectiveFlags = inst.Flags;
                if (isTransparent)
                {
                    effectiveFlags |= CadInstanceFlags.TransparentOit;
                }

                gpuInstances[outIdx] = new GpuCadInstance
                {
                    ModelTransform = inst.ModelTransform,
                    NormalTransform = normalTransform,
                    WorldBoundsCenterRadius = new Vector4(worldCenter, worldRadius),
                    WorldBoundsExtent = new Vector4(worldExtent, 1.0f),
                    TintColor = inst.TintColor,
                    HighlightColor = inst.HighlightColor,
                    MeshBatchIndex = (uint)batchIndex,
                    MaterialIndex = (uint)matIdx,
                    Flags = (uint)effectiveFlags,
                    ObjectId = inst.ObjectId,
                    ClipPlaneMask = inst.ClipPlaneMask,
                    ScalarMin = inst.ScalarMin,
                    ScalarMax = inst.ScalarMax,
                    HighlightIntensity = inst.HighlightIntensity,
                };
            }

            if (float.IsFinite(sceneMin.X) && float.IsFinite(sceneMax.X))
            {
                sceneBoundsCenter = (sceneMin + sceneMax) * 0.5f;
                sceneBoundsRadius = MathF.Max((sceneMax - sceneMin).Length() * 0.75f, 2.0f);
            }
            else
            {
                sceneBoundsCenter = Vector3.Zero;
                sceneBoundsRadius = 10.0f;
            }

            uint slotCursor = 0;
            uint vertsPerEdge = payload.EdgeHighlightStyle.JitterAmount > 0.0f ? 18u : 6u;
            var gpuBatches = new GpuCadMeshBatch[batches.Count];
            var gpuBatchDraws = new GpuCadBatchDrawInfoAligned[batches.Count];
            var initialIndexed = new GpuCadDrawIndexedIndirect[batches.Count];
            var initialWire = new GpuCadDrawIndirect[batches.Count];
            var initialEdge = new GpuCadDrawIndirect[batches.Count];
            var batchWriteCursors = new uint[batches.Count];

            for (int b = 0; b < batches.Count; b++)
            {
                CompiledBatchInfo batch = batches[b];
                batch.FirstVisibleSlot = slotCursor;
                batchWriteCursors[b] = slotCursor;
                slotCursor += batch.InstanceCapacity;

                CadMeshData mesh = payload.Meshes[batch.MeshIndex];
                uint batchFlags = 0;
                if (batch.TransparentOit) batchFlags |= 1u;
                if (batch.DoubleSided) batchFlags |= 2u;
                if (batch.EdgeCount > 0) batchFlags |= 4u;
                if (batch.CastSectionCap) batchFlags |= 8u;

                gpuBatches[b] = new GpuCadMeshBatch
                {
                    FirstIndex = batch.FirstIndex,
                    IndexCount = batch.IndexCount,
                    BaseVertex = batch.BaseVertex,
                    EdgeOffset = batch.EdgeOffset,
                    EdgeCount = batch.EdgeCount,
                    FirstVisibleSlot = batch.FirstVisibleSlot,
                    InstanceCapacity = batch.InstanceCapacity,
                    Flags = batchFlags,
                    LocalBoundsMin = new Vector4(mesh.LocalBoundsMin, mesh.LocalBoundingRadius),
                    LocalBoundsMax = new Vector4(mesh.LocalBoundsMax, 0f),
                };

                gpuBatchDraws[b] = new GpuCadBatchDrawInfoAligned
                {
                    BatchIndex = (uint)b,
                    FirstVisibleSlot = batch.FirstVisibleSlot,
                    FirstIndex = batch.FirstIndex,
                    BaseVertex = batch.BaseVertex,
                    EdgeOffset = batch.EdgeOffset,
                    EdgeVertsPerEdge = vertsPerEdge,
                };

                initialIndexed[b] = new GpuCadDrawIndexedIndirect
                {
                    IndexCount = batch.IndexCount,
                    InstanceCount = 0,
                    FirstIndex = batch.FirstIndex,
                    BaseVertex = batch.BaseVertex,
                    FirstInstance = 0,
                };
                initialWire[b] = new GpuCadDrawIndirect
                {
                    VertexCount = batch.IndexCount,
                    InstanceCount = 0,
                    FirstVertex = 0,
                    FirstInstance = 0,
                };
                initialEdge[b] = new GpuCadDrawIndirect
                {
                    VertexCount = batch.EdgeCount * vertsPerEdge,
                    InstanceCount = 0,
                    FirstVertex = 0,
                    FirstInstance = 0,
                };
            }

            uint[] initialVisibleIds = new uint[Math.Max(1u, slotCursor)];
            for (int i = 0; i < instanceCount; i++)
            {
                uint bIdx = gpuInstances[i].MeshBatchIndex;
                uint slot = batchWriteCursors[bIdx]++;
                if (slot < (uint)initialVisibleIds.Length)
                {
                    initialVisibleIds[slot] = (uint)i;
                }
            }

            uint instBytes = checked((uint)instanceCount * (uint)Unsafe.SizeOf<GpuCadInstance>());
            uint batchBytes = checked((uint)batches.Count * (uint)Unsafe.SizeOf<GpuCadMeshBatch>());
            uint batchDrawBytes = checked((uint)batches.Count * BatchUniformStride);
            uint indexedIndirectBytes = checked((uint)batches.Count * (uint)Unsafe.SizeOf<GpuCadDrawIndexedIndirect>());
            uint wireIndirectBytes = checked((uint)batches.Count * (uint)Unsafe.SizeOf<GpuCadDrawIndirect>());
            uint edgeIndirectBytes = checked((uint)batches.Count * (uint)Unsafe.SizeOf<GpuCadDrawIndirect>());
            uint visibleIdBytes = checked((uint)Math.Max(1u, slotCursor) * sizeof(uint));

            EnsureBuffer(ref state.InstanceBuffer, instBytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Instances", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.MeshBatchBuffer, batchBytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Mesh Batches", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.BatchDrawInfoBuffer, batchDrawBytes, BufferUsage.Uniform | BufferUsage.CopyDst, "CAD Batch Draw Uniforms", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.IndexedIndirectBuffer, indexedIndirectBytes, BufferUsage.Indirect | BufferUsage.Storage | BufferUsage.CopyDst, "CAD Indexed Indirect Args", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.WireframeIndirectBuffer, wireIndirectBytes, BufferUsage.Indirect | BufferUsage.Storage | BufferUsage.CopyDst, "CAD Wireframe Indirect Args", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.EdgeIndirectBuffer, edgeIndirectBytes, BufferUsage.Indirect | BufferUsage.Storage | BufferUsage.CopyDst, "CAD Edge Indirect Args", ref state.BindGroupGeneration);
            EnsureBuffer(ref state.VisibleInstanceIdsBuffer, visibleIdBytes, BufferUsage.Storage | BufferUsage.CopyDst, "CAD Visible Instance IDs", ref state.BindGroupGeneration);

            state.InstanceBuffer!.Write(gpuInstances);
            state.MeshBatchBuffer!.Write(gpuBatches);
            state.BatchDrawInfoBuffer!.Write(gpuBatchDraws);
            state.IndexedIndirectBuffer!.Write(initialIndexed);
            state.WireframeIndirectBuffer!.Write(initialWire);
            state.EdgeIndirectBuffer!.Write(initialEdge);
            state.VisibleInstanceIdsBuffer!.Write(initialVisibleIds);

            instanceUploadBytes = (ulong)instBytes + batchBytes + batchDrawBytes;
        }

        private void UploadUniformsStaging(
            CadViewportGpuState state,
            CadViewportPayload payload,
            uint width,
            uint height,
            int batchCount,
            bool useOit,
            bool useHiZ,
            bool hasAnyWireframe,
            Vector3 sceneBoundsCenter,
            float sceneBoundsRadius,
            List<int> stencilCapPlanes)
        {
            Matrix4x4 viewProj = payload.View * payload.Projection;
            Matrix4x4.Invert(viewProj, out Matrix4x4 invViewProj);
            Matrix4x4.Invert(payload.View, out Matrix4x4 invView);
            Vector3 cameraPos = invView.Translation;
            Vector3 cameraForward = Vector3.Normalize(new Vector3(-payload.View.M13, -payload.View.M23, -payload.View.M33));
            if (!float.IsFinite(cameraForward.X))
            {
                cameraForward = -Vector3.UnitZ;
            }

            uint cullFlags = 0;
            if (payload.CullingMode.HasFlag(CadCullingMode.Frustum)) cullFlags |= 1u;
            if (useHiZ) cullFlags |= 2u;
            if (payload.CullingMode.HasFlag(CadCullingMode.SectionBounds)) cullFlags |= 4u;

            uint renderFlags = 0;
            if (payload.ScientificOptions.ToneMapAces) renderFlags |= 1u;
            if (useOit) renderFlags |= 2u;
            if (payload.WireframeStyle.Enabled) renderFlags |= 4u;
            if (payload.IsOrthographic) renderFlags |= 8u;

            CadScientificOptions sci = payload.ScientificOptions;
            CadWireframeStyle wire = payload.WireframeStyle;
            CadEdgeHighlightStyle edge = payload.EdgeHighlightStyle;

            int clipCount = Math.Min(payload.ClippingPlanes.Count, 8);

            var mainUniforms = new GpuCadViewportUniforms
            {
                Projection = payload.Projection,
                View = payload.View,
                ViewProjection = viewProj,
                InverseViewProjection = invViewProj,
                CameraPositionNear = new Vector4(cameraPos, payload.NearPlane),
                CameraForwardFar = new Vector4(cameraForward, payload.FarPlane),
                ViewportParams = new Vector4(width, height, 1.0f / width, 1.0f / height),
                HizParams = new Vector4(
                    useHiZ ? state.HiZWidth : 0f,
                    useHiZ ? state.HiZHeight : 0f,
                    useHiZ ? state.HiZMipCount : 0f,
                    sci.HiZDepthBias),
                CullInstanceCount = (uint)payload.Instances.Count,
                CullBatchCount = (uint)batchCount,
                CullFlags = cullFlags,
                ActiveClipPlaneCount = (uint)clipCount,
                VisualizationMode = (uint)payload.VisualizationMode,
                Colormap = (uint)sci.Colormap,
                LightCount = (uint)Math.Min(payload.Lights.Count, 16),
                RenderFlags = renderFlags,
                AmbientAndEnv = new Vector4(sci.EffectiveSkyColor, sci.IblIntensity),
                GroundAndExposure = new Vector4(sci.EffectiveGroundColor, sci.Exposure),
                WireframeColor = wire.Color,
                WireframeParams = new Vector4(
                    wire.LineWidth,
                    wire.DepthBias,
                    wire.Opacity,
                    wire.HighlightWidthMultiplier),
                EdgeVisibleColor = edge.VisibleColor,
                EdgeOccludedColor = edge.OccludedColor,
                EdgeOptions0 = new Vector4(
                    edge.Width,
                    MathF.Cos(edge.CreaseAngleDegrees * (MathF.PI / 180.0f)),
                    edge.OccludedDashLength,
                    edge.OccludedGapLength),
                EdgeOptions1 = new Vector4(
                    (uint)edge.Display,
                    edge.ExtensionLength,
                    edge.JitterAmount,
                    edge.HighlightWidthMultiplier),
                ScientificParams = new Vector4(
                    sci.IsolineCount,
                    sci.IsolineWidth,
                    sci.ZebraStripeFrequency,
                    sci.DraftMinimumAngleDegrees * (MathF.PI / 180.0f)),
                DraftPullDirection = new Vector4(
                    sci.EffectiveDraftPullDirection,
                    sci.OitDepthWeightScale),
                SectionCapParams = new Vector4(
                    stencilCapPlanes.Count > 0 ? stencilCapPlanes[0] : 0f,
                    sceneBoundsRadius * 2.0f,
                    sci.SectionRimWidth,
                    sci.SectionRimIntensity),
                SectionCapOrigin = new Vector4(sceneBoundsCenter, 0f),
            };

            Span<Vector4> frustumPlanes = stackalloc Vector4[6];
            CadGeometryProcessor.ExtractFrustumPlanes(viewProj, frustumPlanes);
            for (int i = 0; i < 6; i++)
            {
                mainUniforms.SetFrustumPlane(i, frustumPlanes[i]);
            }

            for (int i = 0; i < clipCount; i++)
            {
                mainUniforms.SetClipPlane(i, payload.ClippingPlanes[i].ToGpu());
            }

            Span<GpuCadViewportUniforms> staging = stackalloc GpuCadViewportUniforms[(int)UniformStagingSlots];
            staging[0] = mainUniforms;

            // Slot 1: Occluder-only depth prepass (frustum + section + occluders_only, no Hi-Z test)
            GpuCadViewportUniforms prepassUniforms = mainUniforms;
            prepassUniforms.CullFlags = (cullFlags & ~2u) | 8u;
            prepassUniforms.HizParams = Vector4.Zero;
            staging[1] = prepassUniforms;

            // Slots 2..9: Per-plane stencil section cap uniforms
            for (int i = 0; i < 8; i++)
            {
                GpuCadViewportUniforms capUniforms = mainUniforms;
                capUniforms.SectionCapParams.X = i;
                staging[2 + i] = capUniforms;
            }

            state.UniformsStagingBuffer.Write(staging);
        }

        private void EnsureViewportBindGroups(CadViewportGpuState state, bool useOit, uint sampleCount)
        {
            IWebGpuApi wgpu = _context!.Api;
            Device* device = _context.Device;

            int gen = HashCode.Combine(
                state.VertexBuffer?.GetHashCode() ?? 0,
                state.IndexBuffer?.GetHashCode() ?? 0,
                state.EdgeBuffer?.GetHashCode() ?? 0,
                state.MaterialBuffer?.GetHashCode() ?? 0,
                state.LightBuffer?.GetHashCode() ?? 0,
                state.InstanceBuffer?.GetHashCode() ?? 0,
                state.MeshBatchBuffer?.GetHashCode() ?? 0,
                HashCode.Combine(
                    state.BatchDrawInfoBuffer?.GetHashCode() ?? 0,
                    state.IndexedIndirectBuffer?.GetHashCode() ?? 0,
                    state.WireframeIndirectBuffer?.GetHashCode() ?? 0,
                    state.EdgeIndirectBuffer?.GetHashCode() ?? 0,
                    state.VisibleInstanceIdsBuffer?.GetHashCode() ?? 0,
                    (nint)state.HiZFullView));

            if (state.BindGroupGeneration != gen || state.CullBindGroup == null)
            {
                state.ReleaseBindGroups();

                // 1. Compute Cull BindGroup
                var cullEntries = stackalloc BindGroupEntry[9];
                cullEntries[0] = BufferEntry(0, state.UniformsBuffer, UniformSlotBytes);
                cullEntries[1] = BufferEntry(1, state.InstanceBuffer!);
                cullEntries[2] = BufferEntry(2, state.MeshBatchBuffer!);
                cullEntries[3] = BufferEntry(3, state.IndexedIndirectBuffer!);
                cullEntries[4] = BufferEntry(4, state.WireframeIndirectBuffer!);
                cullEntries[5] = BufferEntry(5, state.EdgeIndirectBuffer!);
                cullEntries[6] = BufferEntry(6, state.VisibleInstanceIdsBuffer!);
                cullEntries[7] = BufferEntry(7, state.CullStatsBuffer);
                cullEntries[8] = new BindGroupEntry { Binding = 8, TextureView = state.HiZFullView };
                var cullDesc = new BindGroupDescriptor
                {
                    Layout = _cullBindGroupLayout,
                    EntryCount = 9,
                    Entries = cullEntries,
                };
                state.CullBindGroup = wgpu.DeviceCreateBindGroup(device, &cullDesc);

                // 2. Surface Scene BindGroup (group 0)
                var surfaceEntries = stackalloc BindGroupEntry[5];
                surfaceEntries[0] = BufferEntry(0, state.UniformsBuffer, UniformSlotBytes);
                surfaceEntries[1] = BufferEntry(1, state.InstanceBuffer!);
                surfaceEntries[2] = BufferEntry(2, state.VisibleInstanceIdsBuffer!);
                surfaceEntries[3] = BufferEntry(3, state.MaterialBuffer!);
                surfaceEntries[4] = BufferEntry(4, state.LightBuffer!);
                var surfaceDesc = new BindGroupDescriptor
                {
                    Layout = _surfaceSceneLayout,
                    EntryCount = 5,
                    Entries = surfaceEntries,
                };
                state.SurfaceSceneBindGroup = wgpu.DeviceCreateBindGroup(device, &surfaceDesc);

                // 3. BatchDraw Dynamic Uniform BindGroup (group 2 for PBR, group 1 for wireframe & edges)
                var batchEntry = new BindGroupEntry
                {
                    Binding = 0,
                    Buffer = state.BatchDrawInfoBuffer!.BufferPtr,
                    Offset = 0,
                    Size = 32,
                };
                var batchDesc = new BindGroupDescriptor
                {
                    Layout = _batchDrawLayout,
                    EntryCount = 1,
                    Entries = &batchEntry,
                };
                state.BatchDrawBindGroup = wgpu.DeviceCreateBindGroup(device, &batchDesc);

                // 4. Wireframe BindGroup (group 0)
                var wireEntries = stackalloc BindGroupEntry[5];
                wireEntries[0] = BufferEntry(0, state.UniformsBuffer, UniformSlotBytes);
                wireEntries[1] = BufferEntry(1, state.InstanceBuffer!);
                wireEntries[2] = BufferEntry(2, state.VisibleInstanceIdsBuffer!);
                wireEntries[3] = BufferEntry(3, state.VertexBuffer!);
                wireEntries[4] = BufferEntry(4, state.IndexBuffer!);
                var wireDesc = new BindGroupDescriptor
                {
                    Layout = _wireframeLayout,
                    EntryCount = 5,
                    Entries = wireEntries,
                };
                state.WireframeBindGroup = wgpu.DeviceCreateBindGroup(device, &wireDesc);

                // 5. Edge Highlight BindGroup (group 0)
                var edgeEntries = stackalloc BindGroupEntry[4];
                edgeEntries[0] = BufferEntry(0, state.UniformsBuffer, UniformSlotBytes);
                edgeEntries[1] = BufferEntry(1, state.InstanceBuffer!);
                edgeEntries[2] = BufferEntry(2, state.VisibleInstanceIdsBuffer!);
                edgeEntries[3] = BufferEntry(3, state.EdgeBuffer!);
                var edgeDesc = new BindGroupDescriptor
                {
                    Layout = _edgeLayout,
                    EntryCount = 4,
                    Entries = edgeEntries,
                };
                state.EdgeBindGroup = wgpu.DeviceCreateBindGroup(device, &edgeDesc);

                state.BindGroupGeneration = gen;
            }

            if (useOit && state.OitAccumTexture != null && state.OitRevealTexture != null)
            {
                int oitGen = HashCode.Combine(
                    state.OitAccumTexture.Id,
                    state.OitAccumTexture.ViewGeneration,
                    state.OitRevealTexture.Id,
                    state.OitRevealTexture.ViewGeneration,
                    sampleCount);
                if (state.OitBindGroupGeneration != oitGen || state.OitCompositeBindGroup == null)
                {
                    if (state.OitCompositeBindGroup != null)
                    {
                        wgpu.BindGroupRelease(state.OitCompositeBindGroup);
                        state.OitCompositeBindGroup = null;
                    }
                    var oitEntries = stackalloc BindGroupEntry[2];
                    if (sampleCount == 4)
                    {
                        oitEntries[0] = new BindGroupEntry { Binding = 2, TextureView = state.OitAccumTexture.ViewPtr };
                        oitEntries[1] = new BindGroupEntry { Binding = 3, TextureView = state.OitRevealTexture.ViewPtr };
                    }
                    else
                    {
                        oitEntries[0] = new BindGroupEntry { Binding = 0, TextureView = state.OitAccumTexture.ViewPtr };
                        oitEntries[1] = new BindGroupEntry { Binding = 1, TextureView = state.OitRevealTexture.ViewPtr };
                    }
                    var oitDesc = new BindGroupDescriptor
                    {
                        Layout = sampleCount == 4 ? _oitCompositeMsaaLayout : _oitCompositeSingleLayout,
                        EntryCount = 2,
                        Entries = oitEntries,
                    };
                    state.OitCompositeBindGroup = wgpu.DeviceCreateBindGroup(device, &oitDesc);
                    state.OitBindGroupGeneration = oitGen;
                }
            }
        }

        private void EnsureSharedLayoutsAndPool(Compositor compositor)
        {
            if (_surfacePipelineLayout != null)
            {
                return;
            }

            IWebGpuApi wgpu = compositor.Context.Api;
            Device* device = compositor.Context.Device;
            _textureArrayPool = new CadTextureArrayPool(compositor.Context);

            // 1. Compute Cull Layout
            var cullEntries = stackalloc BindGroupLayoutEntry[9];
            cullEntries[0] = BufferLayoutEntry(0, ShaderStage.Compute, BufferBindingType.Uniform, false);
            cullEntries[1] = BufferLayoutEntry(1, ShaderStage.Compute, BufferBindingType.ReadOnlyStorage, false);
            cullEntries[2] = BufferLayoutEntry(2, ShaderStage.Compute, BufferBindingType.ReadOnlyStorage, false);
            cullEntries[3] = BufferLayoutEntry(3, ShaderStage.Compute, BufferBindingType.Storage, false);
            cullEntries[4] = BufferLayoutEntry(4, ShaderStage.Compute, BufferBindingType.Storage, false);
            cullEntries[5] = BufferLayoutEntry(5, ShaderStage.Compute, BufferBindingType.Storage, false);
            cullEntries[6] = BufferLayoutEntry(6, ShaderStage.Compute, BufferBindingType.Storage, false);
            cullEntries[7] = BufferLayoutEntry(7, ShaderStage.Compute, BufferBindingType.Storage, false);
            cullEntries[8] = TextureLayoutEntry(8, ShaderStage.Compute, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, false);
            var cullBglDesc = new BindGroupLayoutDescriptor { EntryCount = 9, Entries = cullEntries };
            _cullBindGroupLayout = wgpu.DeviceCreateBindGroupLayout(device, &cullBglDesc);
            _cullPipelineLayout = CreatePipelineLayout(wgpu, device, _cullBindGroupLayout);

            // 2. Hi-Z Compute Layouts
            var hizDstEntries = stackalloc BindGroupLayoutEntry[2];
            hizDstEntries[0] = BufferLayoutEntry(0, ShaderStage.Compute, BufferBindingType.Uniform, true);
            hizDstEntries[1] = new BindGroupLayoutEntry
            {
                Binding = 1,
                Visibility = ShaderStage.Compute,
                StorageTexture = new StorageTextureBindingLayout
                {
                    Access = StorageTextureAccess.WriteOnly,
                    Format = TextureFormat.R32float,
                    ViewDimension = TextureViewDimension.Dimension2D,
                },
            };
            var hizDstDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = hizDstEntries };
            _hizDstLayout = wgpu.DeviceCreateBindGroupLayout(device, &hizDstDesc);

            var hizSrcDepth2DEntry = TextureLayoutEntry(0, ShaderStage.Compute, TextureSampleType.Depth, TextureViewDimension.Dimension2D, false);
            var hizSrcDepth2DDesc = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &hizSrcDepth2DEntry };
            _hizSrcDepth2DLayout = wgpu.DeviceCreateBindGroupLayout(device, &hizSrcDepth2DDesc);

            var hizSrcDepthMsaaEntry = TextureLayoutEntry(1, ShaderStage.Compute, TextureSampleType.Depth, TextureViewDimension.Dimension2D, true);
            var hizSrcDepthMsaaDesc = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &hizSrcDepthMsaaEntry };
            _hizSrcDepthMsaaLayout = wgpu.DeviceCreateBindGroupLayout(device, &hizSrcDepthMsaaDesc);

            var hizSrcMipEntry = TextureLayoutEntry(2, ShaderStage.Compute, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, false);
            var hizSrcMipDesc = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &hizSrcMipEntry };
            _hizSrcMipLayout = wgpu.DeviceCreateBindGroupLayout(device, &hizSrcMipDesc);

            _hizCopyDepthLayout = CreatePipelineLayout(wgpu, device, _hizDstLayout, _hizSrcDepth2DLayout);
            _hizCopyDepthMsaaLayout = CreatePipelineLayout(wgpu, device, _hizDstLayout, _hizSrcDepthMsaaLayout);
            _hizDownsampleLayout = CreatePipelineLayout(wgpu, device, _hizDstLayout, _hizSrcMipLayout);

            // 3. Surface PBR Scene + Bindless Texture Array + Dynamic BatchDraw Layouts
            var surfaceEntries = stackalloc BindGroupLayoutEntry[5];
            surfaceEntries[0] = BufferLayoutEntry(0, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.Uniform, false);
            surfaceEntries[1] = BufferLayoutEntry(1, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.ReadOnlyStorage, false);
            surfaceEntries[2] = BufferLayoutEntry(2, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            surfaceEntries[3] = BufferLayoutEntry(3, ShaderStage.Fragment, BufferBindingType.ReadOnlyStorage, false);
            surfaceEntries[4] = BufferLayoutEntry(4, ShaderStage.Fragment, BufferBindingType.ReadOnlyStorage, false);
            var surfaceBglDesc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = surfaceEntries };
            _surfaceSceneLayout = wgpu.DeviceCreateBindGroupLayout(device, &surfaceBglDesc);

            var texArrayEntries = stackalloc BindGroupLayoutEntry[2];
            texArrayEntries[0] = new BindGroupLayoutEntry
            {
                Binding = 0,
                Visibility = ShaderStage.Fragment,
                Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Filtering },
            };
            texArrayEntries[1] = TextureLayoutEntry(1, ShaderStage.Fragment, TextureSampleType.Float, TextureViewDimension.Dimension2DArray, false);
            var texArrayBglDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = texArrayEntries };
            _surfaceTextureArrayLayout = wgpu.DeviceCreateBindGroupLayout(device, &texArrayBglDesc);

            var batchEntry = BufferLayoutEntry(0, ShaderStage.Vertex, BufferBindingType.Uniform, true);
            var batchBglDesc = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &batchEntry };
            _batchDrawLayout = wgpu.DeviceCreateBindGroupLayout(device, &batchBglDesc);

            _surfacePipelineLayout = CreatePipelineLayout(wgpu, device, _surfaceSceneLayout, _surfaceTextureArrayLayout, _batchDrawLayout);

            // Bindless texture array bind group (created ONCE for the entire pipeline lifetime!)
            var texBgEntries = stackalloc BindGroupEntry[2];
            texBgEntries[0] = new BindGroupEntry { Binding = 0, Sampler = _textureArrayPool.SamplerPtr };
            texBgEntries[1] = new BindGroupEntry { Binding = 1, TextureView = _textureArrayPool.ArrayViewPtr };
            var texBgDesc = new BindGroupDescriptor
            {
                Layout = _surfaceTextureArrayLayout,
                EntryCount = 2,
                Entries = texBgEntries,
            };
            _textureArrayBindGroup = wgpu.DeviceCreateBindGroup(device, &texBgDesc);

            // 4. Wireframe Layout
            var wireEntries = stackalloc BindGroupLayoutEntry[5];
            wireEntries[0] = BufferLayoutEntry(0, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.Uniform, false);
            wireEntries[1] = BufferLayoutEntry(1, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.ReadOnlyStorage, false);
            wireEntries[2] = BufferLayoutEntry(2, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            wireEntries[3] = BufferLayoutEntry(3, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            wireEntries[4] = BufferLayoutEntry(4, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            var wireBglDesc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = wireEntries };
            _wireframeLayout = wgpu.DeviceCreateBindGroupLayout(device, &wireBglDesc);
            _wireframePipelineLayout = CreatePipelineLayout(wgpu, device, _wireframeLayout, _batchDrawLayout);

            // 5. CAD Feature Edge Layout
            var edgeEntries = stackalloc BindGroupLayoutEntry[4];
            edgeEntries[0] = BufferLayoutEntry(0, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.Uniform, false);
            edgeEntries[1] = BufferLayoutEntry(1, ShaderStage.Vertex | ShaderStage.Fragment, BufferBindingType.ReadOnlyStorage, false);
            edgeEntries[2] = BufferLayoutEntry(2, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            edgeEntries[3] = BufferLayoutEntry(3, ShaderStage.Vertex, BufferBindingType.ReadOnlyStorage, false);
            var edgeBglDesc = new BindGroupLayoutDescriptor { EntryCount = 4, Entries = edgeEntries };
            _edgeLayout = wgpu.DeviceCreateBindGroupLayout(device, &edgeBglDesc);
            _edgePipelineLayout = CreatePipelineLayout(wgpu, device, _edgeLayout, _batchDrawLayout);

            // 6. OIT Composite Layouts (1x and 4x MSAA)
            var oitSingleEntries = stackalloc BindGroupLayoutEntry[2];
            oitSingleEntries[0] = TextureLayoutEntry(0, ShaderStage.Fragment, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, false);
            oitSingleEntries[1] = TextureLayoutEntry(1, ShaderStage.Fragment, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, false);
            var oitSingleDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = oitSingleEntries };
            _oitCompositeSingleLayout = wgpu.DeviceCreateBindGroupLayout(device, &oitSingleDesc);
            _oitCompositeSinglePipelineLayout = CreatePipelineLayout(wgpu, device, _oitCompositeSingleLayout);

            var oitMsaaEntries = stackalloc BindGroupLayoutEntry[2];
            oitMsaaEntries[0] = TextureLayoutEntry(2, ShaderStage.Fragment, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, true);
            oitMsaaEntries[1] = TextureLayoutEntry(3, ShaderStage.Fragment, TextureSampleType.UnfilterableFloat, TextureViewDimension.Dimension2D, true);
            var oitMsaaDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = oitMsaaEntries };
            _oitCompositeMsaaLayout = wgpu.DeviceCreateBindGroupLayout(device, &oitMsaaDesc);
            _oitCompositeMsaaPipelineLayout = CreatePipelineLayout(wgpu, device, _oitCompositeMsaaLayout);
        }

        private void EnsureComputePipelines(Compositor compositor, bool needHiZ, uint sampleCount)
        {
            if (_resetIndirectPipeline == null || _cullInstancesPipeline == null)
            {
                ShaderModule* cullMod = compositor.PipelineCache.GetOrCreateShader(
                    "CadCullCompute_v1",
                    CullComputeShaderCode,
                    "CAD Compute Cull Shader");
                _resetIndirectPipeline = compositor.PipelineCache.GetOrCreateComputePipeline(
                    "CadResetIndirect_v1",
                    cullMod,
                    "cs_reset_indirect",
                    _cullPipelineLayout);
                _cullInstancesPipeline = compositor.PipelineCache.GetOrCreateComputePipeline(
                    "CadCullInstances_v1",
                    cullMod,
                    "cs_cull_instances",
                    _cullPipelineLayout);
            }

            if (needHiZ)
            {
                ShaderModule* hizMod = compositor.PipelineCache.GetOrCreateShader(
                    "CadHiZBuild_v1",
                    HiZBuildShaderCode,
                    "CAD Hi-Z Pyramid Shader");
                if (sampleCount == 4 && _hizCopyDepthMsaaPipeline == null)
                {
                    _hizCopyDepthMsaaPipeline = compositor.PipelineCache.GetOrCreateComputePipeline(
                        "CadHiZCopyDepthMsaa_v1",
                        hizMod,
                        "cs_hiz_copy_depth_msaa",
                        _hizCopyDepthMsaaLayout);
                }
                else if (sampleCount == 1 && _hizCopyDepthPipeline == null)
                {
                    _hizCopyDepthPipeline = compositor.PipelineCache.GetOrCreateComputePipeline(
                        "CadHiZCopyDepth_v1",
                        hizMod,
                        "cs_hiz_copy_depth",
                        _hizCopyDepthLayout);
                }
                if (_hizDownsamplePipeline == null)
                {
                    _hizDownsamplePipeline = compositor.PipelineCache.GetOrCreateComputePipeline(
                        "CadHiZDownsample_v1",
                        hizMod,
                        "cs_hiz_downsample",
                        _hizDownsampleLayout);
                }
            }
        }

        private void EnsureRenderPipelines(
            Compositor compositor,
            TextureFormat colorFormat,
            uint sampleCount,
            bool needOpaque,
            bool needTransparent,
            bool needDepthPrepass,
            bool needSectionCap,
            bool needOit,
            bool needWireframe,
            bool needEdges,
            CadEdgeHighlightStyle edgeStyle,
            bool hasHighlighted)
        {
            if (colorFormat != _pipelineColorFormat)
            {
                ReleaseColorFormatRenderPipelines(_context!.Api);
                _pipelineColorFormat = colorFormat;
            }

            ShaderModule* pbrMod = compositor.PipelineCache.GetOrCreateShader(
                "CadPbrSurface_v1",
                PbrSurfaceShaderCode,
                "CAD glTF 2.0 PBR Surface Shader");

            if (needOpaque)
            {
                ref RenderPipeline* backCull = ref (sampleCount == 4 ? ref _opaqueBackCullMsaa : ref _opaqueBackCullSingle);
                ref RenderPipeline* doubleSided = ref (sampleCount == 4 ? ref _opaqueDoubleSidedMsaa : ref _opaqueDoubleSidedSingle);
                if (backCull == null)
                {
                    backCull = CreateCadSurfacePipeline(pbrMod, "fs_cad_opaque", colorFormat, CullMode.Back, sampleCount, depthWrite: true, CompareFunction.LessEqual, ColorWriteMask.All);
                }
                if (doubleSided == null)
                {
                    doubleSided = CreateCadSurfacePipeline(pbrMod, "fs_cad_opaque", colorFormat, CullMode.None, sampleCount, depthWrite: true, CompareFunction.LessEqual, ColorWriteMask.All);
                }
            }

            if (needTransparent && !needOit)
            {
                ref RenderPipeline* alphaBlend = ref (sampleCount == 4 ? ref _alphaBlendMsaa : ref _alphaBlendSingle);
                if (alphaBlend == null)
                {
                    alphaBlend = CreateCadSurfacePipeline(pbrMod, "fs_cad_opaque", colorFormat, CullMode.None, sampleCount, depthWrite: false, CompareFunction.LessEqual, ColorWriteMask.All);
                }
            }

            if (needDepthPrepass)
            {
                ref RenderPipeline* prepass = ref (sampleCount == 4 ? ref _depthPrepassMsaa : ref _depthPrepassSingle);
                ref RenderPipeline* prepassDs = ref (sampleCount == 4 ? ref _depthPrepassDoubleSidedMsaa : ref _depthPrepassDoubleSidedSingle);
                if (prepass == null)
                {
                    prepass = CreateCadDepthOnlyPipeline(pbrMod, sampleCount, CullMode.Back);
                }
                if (prepassDs == null)
                {
                    prepassDs = CreateCadDepthOnlyPipeline(pbrMod, sampleCount, CullMode.None);
                }
            }

            if (needSectionCap)
            {
                ref RenderPipeline* stencilPipe = ref (sampleCount == 4 ? ref _sectionStencilMsaa : ref _sectionStencilSingle);
                ref RenderPipeline* capPipe = ref (sampleCount == 4 ? ref _sectionCapMsaa : ref _sectionCapSingle);
                if (stencilPipe == null)
                {
                    stencilPipe = CreateSectionStencilPipeline(pbrMod, colorFormat, sampleCount);
                }
                if (capPipe == null)
                {
                    capPipe = CreateSectionCapQuadPipeline(pbrMod, colorFormat, sampleCount);
                }
            }

            if (needOit)
            {
                ref RenderPipeline* oitAccum = ref (sampleCount == 4 ? ref _oitAccumMsaa : ref _oitAccumSingle);
                if (oitAccum == null)
                {
                    oitAccum = CreateOitAccumPipeline(pbrMod, sampleCount);
                }

                ShaderModule* oitResolveMod = compositor.PipelineCache.GetOrCreateShader(
                    "CadOitComposite_v1",
                    OitCompositeShaderCode,
                    "CAD WBOIT Composite Shader");
                ref RenderPipeline* oitComposite = ref (sampleCount == 4 ? ref _oitCompositeMsaa : ref _oitCompositeSingle);
                if (oitComposite == null)
                {
                    oitComposite = CreateOitCompositePipeline(oitResolveMod, colorFormat, sampleCount == 4);
                }
            }

            if (needWireframe)
            {
                uint wireSamples = (sampleCount == 4) ? 4u : 1u;
                ref RenderPipeline* wirePipe = ref (wireSamples == 4 ? ref _wireframeMsaa : ref _wireframeSingle);
                if (wirePipe == null)
                {
                    ShaderModule* wireMod = compositor.PipelineCache.GetOrCreateShader(
                        "CadWireframe_v1",
                        WireframeShaderCode,
                        "CAD Barycentric Wireframe Shader");
                    wirePipe = CreateStorageOverlayPipeline(
                        wireMod,
                        "vs_cad_wireframe",
                        "fs_cad_wireframe",
                        _wireframePipelineLayout,
                        colorFormat,
                        wireSamples,
                        CompareFunction.LessEqual);
                }
            }

            if (needEdges)
            {
                uint edgeSamples = (sampleCount == 4) ? 4u : 1u;
                ShaderModule* edgeMod = compositor.PipelineCache.GetOrCreateShader(
                    "CadEdgeHighlight_v1",
                    EdgeHighlightShaderCode,
                    "CAD Feature Edge & Highlight Shader");

                ref RenderPipeline* visPipe = ref (edgeSamples == 4 ? ref _edgeVisibleMsaa : ref _edgeVisibleSingle);
                if (visPipe == null)
                {
                    visPipe = CreateStorageOverlayPipeline(edgeMod, "vs_cad_edge", "fs_cad_edge_visible", _edgePipelineLayout, colorFormat, edgeSamples, CompareFunction.LessEqual);
                }

                if (edgeStyle.Display.HasFlag(CadEdgeDisplayFlags.Occluded))
                {
                    ref RenderPipeline* occPipe = ref (edgeSamples == 4 ? ref _edgeOccludedMsaa : ref _edgeOccludedSingle);
                    if (occPipe == null)
                    {
                        occPipe = CreateStorageOverlayPipeline(edgeMod, "vs_cad_edge", "fs_cad_edge_occluded", _edgePipelineLayout, colorFormat, edgeSamples, CompareFunction.Greater);
                    }
                }

                if (hasHighlighted && edgeStyle.Display.HasFlag(CadEdgeDisplayFlags.SelectionHighlight))
                {
                    if (edgeStyle.HighlightXRay)
                    {
                        ref RenderPipeline* hlXray = ref (edgeSamples == 4 ? ref _edgeHighlightXRayMsaa : ref _edgeHighlightXRaySingle);
                        if (hlXray == null)
                        {
                            hlXray = CreateStorageOverlayPipeline(edgeMod, "vs_cad_edge_highlight", "fs_cad_edge_highlight", _edgePipelineLayout, colorFormat, edgeSamples, CompareFunction.Always);
                        }
                    }
                    else
                    {
                        ref RenderPipeline* hl = ref (edgeSamples == 4 ? ref _edgeHighlightMsaa : ref _edgeHighlightSingle);
                        if (hl == null)
                        {
                            hl = CreateStorageOverlayPipeline(edgeMod, "vs_cad_edge_highlight", "fs_cad_edge_highlight", _edgePipelineLayout, colorFormat, edgeSamples, CompareFunction.LessEqual);
                        }
                    }
                }
            }
        }

        private RenderPipeline* CreateCadSurfacePipeline(
            ShaderModule* shader,
            string fragmentEntry,
            TextureFormat colorFormat,
            CullMode cullMode,
            uint sampleCount,
            bool depthWrite,
            CompareFunction depthCompare,
            ColorWriteMask writeMask)
        {
            IWebGpuApi wgpu = _context!.Api;
            Span<VertexAttribute> attrs = stackalloc VertexAttribute[5];
            FillCadVertexAttributes(attrs);

            var vsPtr = SilkMarshal.StringToPtr("vs_cad_main");
            var fsPtr = SilkMarshal.StringToPtr(fragmentEntry);
            var labelPtr = SilkMarshal.StringToPtr($"CadPbrSurface_{fragmentEntry}_{cullMode}_{sampleCount}_{depthWrite}");
            try
            {
                var blend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                };
                var target = new ColorTargetState
                {
                    Format = colorFormat,
                    Blend = &blend,
                    WriteMask = writeMask,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 1,
                    Targets = &target,
                };
                var depth = CreateDefaultDepthStencil(depthWrite, depthCompare);
                fixed (VertexAttribute* attrsPtr = attrs)
                {
                    var vbLayout = new VertexBufferLayout
                    {
                        ArrayStride = (uint)Unsafe.SizeOf<GpuCadVertex>(),
                        StepMode = VertexStepMode.Vertex,
                        AttributeCount = 5,
                        Attributes = attrsPtr,
                    };
                    var desc = new RenderPipelineDescriptor
                    {
                        Label = (byte*)labelPtr,
                        Layout = _surfacePipelineLayout,
                        Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 1, Buffers = &vbLayout },
                        Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = cullMode },
                        DepthStencil = &depth,
                        Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                        Fragment = &frag,
                    };
                    RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                    if (pipe == null) throw new InvalidOperationException($"Failed to create CAD surface pipeline ({fragmentEntry}).");
                    return pipe;
                }
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateCadDepthOnlyPipeline(ShaderModule* shader, uint sampleCount, CullMode cullMode)
        {
            IWebGpuApi wgpu = _context!.Api;
            Span<VertexAttribute> attrs = stackalloc VertexAttribute[5];
            FillCadVertexAttributes(attrs);

            var vsPtr = SilkMarshal.StringToPtr("vs_cad_main");
            var fsPtr = SilkMarshal.StringToPtr("fs_cad_depth_only");
            var labelPtr = SilkMarshal.StringToPtr($"CadDepthPrepass_{cullMode}_{sampleCount}");
            try
            {
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 0,
                    Targets = null,
                };
                var depth = CreateDefaultDepthStencil(depthWrite: true, CompareFunction.LessEqual);
                fixed (VertexAttribute* attrsPtr = attrs)
                {
                    var vbLayout = new VertexBufferLayout
                    {
                        ArrayStride = (uint)Unsafe.SizeOf<GpuCadVertex>(),
                        StepMode = VertexStepMode.Vertex,
                        AttributeCount = 5,
                        Attributes = attrsPtr,
                    };
                    var desc = new RenderPipelineDescriptor
                    {
                        Label = (byte*)labelPtr,
                        Layout = _surfacePipelineLayout,
                        Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 1, Buffers = &vbLayout },
                        Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = cullMode },
                        DepthStencil = &depth,
                        Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                        Fragment = &frag,
                    };
                    RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                    if (pipe == null) throw new InvalidOperationException("Failed to create CAD depth prepass pipeline.");
                    return pipe;
                }
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateSectionStencilPipeline(ShaderModule* shader, TextureFormat colorFormat, uint sampleCount)
        {
            IWebGpuApi wgpu = _context!.Api;
            Span<VertexAttribute> attrs = stackalloc VertexAttribute[5];
            FillCadVertexAttributes(attrs);

            var vsPtr = SilkMarshal.StringToPtr("vs_cad_main");
            var fsPtr = SilkMarshal.StringToPtr("fs_cad_section_stencil");
            var labelPtr = SilkMarshal.StringToPtr($"CadSectionStencil_{sampleCount}");
            try
            {
                var target = new ColorTargetState
                {
                    Format = colorFormat,
                    Blend = null,
                    WriteMask = ColorWriteMask.None,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 1,
                    Targets = &target,
                };
                var depth = new DepthStencilState
                {
                    Format = TextureFormat.Depth24PlusStencil8,
                    DepthWriteEnabled = false,
                    DepthCompare = CompareFunction.Always,
                    StencilFront = new StencilFaceState
                    {
                        Compare = CompareFunction.Always,
                        FailOp = StencilOperation.Keep,
                        DepthFailOp = StencilOperation.Keep,
                        PassOp = StencilOperation.IncrementWrap,
                    },
                    StencilBack = new StencilFaceState
                    {
                        Compare = CompareFunction.Always,
                        FailOp = StencilOperation.Keep,
                        DepthFailOp = StencilOperation.Keep,
                        PassOp = StencilOperation.DecrementWrap,
                    },
                    StencilReadMask = 0xFF,
                    StencilWriteMask = 0xFF,
                };
                fixed (VertexAttribute* attrsPtr = attrs)
                {
                    var vbLayout = new VertexBufferLayout
                    {
                        ArrayStride = (uint)Unsafe.SizeOf<GpuCadVertex>(),
                        StepMode = VertexStepMode.Vertex,
                        AttributeCount = 5,
                        Attributes = attrsPtr,
                    };
                    var desc = new RenderPipelineDescriptor
                    {
                        Label = (byte*)labelPtr,
                        Layout = _surfacePipelineLayout,
                        Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 1, Buffers = &vbLayout },
                        Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = CullMode.None },
                        DepthStencil = &depth,
                        Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                        Fragment = &frag,
                    };
                    RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                    if (pipe == null) throw new InvalidOperationException("Failed to create CAD section stencil pipeline.");
                    return pipe;
                }
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateSectionCapQuadPipeline(ShaderModule* shader, TextureFormat colorFormat, uint sampleCount)
        {
            IWebGpuApi wgpu = _context!.Api;
            var vsPtr = SilkMarshal.StringToPtr("vs_cad_section_cap");
            var fsPtr = SilkMarshal.StringToPtr("fs_cad_section_cap");
            var labelPtr = SilkMarshal.StringToPtr($"CadSectionCapQuad_{sampleCount}");
            try
            {
                var blend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                };
                var target = new ColorTargetState
                {
                    Format = colorFormat,
                    Blend = &blend,
                    WriteMask = ColorWriteMask.All,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 1,
                    Targets = &target,
                };
                var stencilFace = new StencilFaceState
                {
                    Compare = CompareFunction.NotEqual,
                    FailOp = StencilOperation.Zero,
                    DepthFailOp = StencilOperation.Zero,
                    PassOp = StencilOperation.Zero,
                };
                var depth = new DepthStencilState
                {
                    Format = TextureFormat.Depth24PlusStencil8,
                    DepthWriteEnabled = true,
                    DepthCompare = CompareFunction.LessEqual,
                    StencilFront = stencilFace,
                    StencilBack = stencilFace,
                    StencilReadMask = 0xFF,
                    StencilWriteMask = 0xFF,
                };
                var desc = new RenderPipelineDescriptor
                {
                    Label = (byte*)labelPtr,
                    Layout = _surfacePipelineLayout,
                    Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 0, Buffers = null },
                    Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = CullMode.None },
                    DepthStencil = &depth,
                    Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                    Fragment = &frag,
                };
                RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                if (pipe == null) throw new InvalidOperationException("Failed to create CAD section cap quad pipeline.");
                return pipe;
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateOitAccumPipeline(ShaderModule* shader, uint sampleCount)
        {
            IWebGpuApi wgpu = _context!.Api;
            Span<VertexAttribute> attrs = stackalloc VertexAttribute[5];
            FillCadVertexAttributes(attrs);

            var vsPtr = SilkMarshal.StringToPtr("vs_cad_main");
            var fsPtr = SilkMarshal.StringToPtr("fs_cad_oit_accum");
            var labelPtr = SilkMarshal.StringToPtr($"CadWboitAccum_{sampleCount}");
            try
            {
                var accumBlend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                };
                var revealBlend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.Zero, DstFactor = BlendFactor.OneMinusSrc, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.Zero, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                };
                var targets = stackalloc ColorTargetState[2];
                targets[0] = new ColorTargetState
                {
                    Format = TextureFormat.Rgba16float,
                    Blend = &accumBlend,
                    WriteMask = ColorWriteMask.All,
                };
                targets[1] = new ColorTargetState
                {
                    Format = TextureFormat.R16float,
                    Blend = &revealBlend,
                    WriteMask = ColorWriteMask.All,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 2,
                    Targets = targets,
                };
                var depth = CreateDefaultDepthStencil(depthWrite: false, CompareFunction.LessEqual);
                fixed (VertexAttribute* attrsPtr = attrs)
                {
                    var vbLayout = new VertexBufferLayout
                    {
                        ArrayStride = (uint)Unsafe.SizeOf<GpuCadVertex>(),
                        StepMode = VertexStepMode.Vertex,
                        AttributeCount = 5,
                        Attributes = attrsPtr,
                    };
                    var desc = new RenderPipelineDescriptor
                    {
                        Label = (byte*)labelPtr,
                        Layout = _surfacePipelineLayout,
                        Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 1, Buffers = &vbLayout },
                        Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = CullMode.None },
                        DepthStencil = &depth,
                        Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                        Fragment = &frag,
                    };
                    RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                    if (pipe == null) throw new InvalidOperationException("Failed to create CAD WBOIT accumulation pipeline.");
                    return pipe;
                }
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateOitCompositePipeline(ShaderModule* shader, TextureFormat colorFormat, bool msaa)
        {
            IWebGpuApi wgpu = _context!.Api;
            var vsPtr = SilkMarshal.StringToPtr("vs_oit_fullscreen");
            var fsPtr = SilkMarshal.StringToPtr(msaa ? "fs_oit_composite_msaa" : "fs_oit_composite");
            var labelPtr = SilkMarshal.StringToPtr(msaa ? "CadWboitCompositeMsaa" : "CadWboitCompositeSingle");
            try
            {
                var blend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                };
                var target = new ColorTargetState
                {
                    Format = colorFormat,
                    Blend = &blend,
                    WriteMask = ColorWriteMask.All,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 1,
                    Targets = &target,
                };
                var desc = new RenderPipelineDescriptor
                {
                    Label = (byte*)labelPtr,
                    Layout = msaa ? _oitCompositeMsaaPipelineLayout : _oitCompositeSinglePipelineLayout,
                    Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 0, Buffers = null },
                    Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = CullMode.None },
                    DepthStencil = null,
                    Multisample = new MultisampleState { Count = 1, Mask = 0xFFFFFFFF },
                    Fragment = &frag,
                };
                RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                if (pipe == null) throw new InvalidOperationException("Failed to create CAD WBOIT composite pipeline.");
                return pipe;
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private RenderPipeline* CreateStorageOverlayPipeline(
            ShaderModule* shader,
            string vsEntry,
            string fsEntry,
            PipelineLayout* layout,
            TextureFormat colorFormat,
            uint sampleCount,
            CompareFunction depthCompare)
        {
            IWebGpuApi wgpu = _context!.Api;
            var vsPtr = SilkMarshal.StringToPtr(vsEntry);
            var fsPtr = SilkMarshal.StringToPtr(fsEntry);
            var labelPtr = SilkMarshal.StringToPtr($"CadOverlay_{fsEntry}_{sampleCount}_{depthCompare}");
            try
            {
                var blend = new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                };
                var target = new ColorTargetState
                {
                    Format = colorFormat,
                    Blend = &blend,
                    WriteMask = ColorWriteMask.All,
                };
                var frag = new FragmentState
                {
                    Module = shader,
                    EntryPoint = (byte*)fsPtr,
                    TargetCount = 1,
                    Targets = &target,
                };
                var depth = CreateDefaultDepthStencil(depthWrite: false, depthCompare);
                var desc = new RenderPipelineDescriptor
                {
                    Label = (byte*)labelPtr,
                    Layout = layout,
                    Vertex = new VertexState { Module = shader, EntryPoint = (byte*)vsPtr, BufferCount = 0, Buffers = null },
                    Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = CullMode.None },
                    DepthStencil = &depth,
                    Multisample = new MultisampleState { Count = sampleCount, Mask = 0xFFFFFFFF },
                    Fragment = &frag,
                };
                RenderPipeline* pipe = wgpu.DeviceCreateRenderPipeline(_context.Device, &desc);
                if (pipe == null) throw new InvalidOperationException($"Failed to create CAD overlay pipeline ({fsEntry}).");
                return pipe;
            }
            finally
            {
                SilkMarshal.Free(vsPtr);
                SilkMarshal.Free(fsPtr);
                SilkMarshal.Free(labelPtr);
            }
        }

        private static void FillCadVertexAttributes(Span<VertexAttribute> attrs)
        {
            attrs[0] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 0, ShaderLocation = 0 };
            attrs[1] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 16, ShaderLocation = 1 };
            attrs[2] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 32, ShaderLocation = 2 };
            attrs[3] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 48, ShaderLocation = 3 };
            attrs[4] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 64, ShaderLocation = 4 };
        }

        private static DepthStencilState CreateDefaultDepthStencil(bool depthWrite, CompareFunction depthCompare) => new()
        {
            Format = TextureFormat.Depth24PlusStencil8,
            DepthWriteEnabled = depthWrite,
            DepthCompare = depthCompare,
            StencilFront = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
            StencilBack = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
            StencilReadMask = 0xFF,
            StencilWriteMask = 0xFF,
        };

        private static RenderPassEncoder* BeginDepthPrepass(
            IWebGpuApi wgpu,
            CommandEncoder* encoder,
            GpuTexture depthTexture)
        {
            var depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = depthTexture.ViewPtr,
                DepthLoadOp = LoadOp.Clear,
                DepthStoreOp = StoreOp.Store,
                DepthClearValue = 1.0f,
                DepthReadOnly = false,
                StencilLoadOp = LoadOp.Clear,
                StencilStoreOp = StoreOp.Store,
                StencilClearValue = 0,
                StencilReadOnly = false,
            };
            var desc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 0,
                ColorAttachments = null,
                DepthStencilAttachment = &depthAttachment,
            };
            return wgpu.CommandEncoderBeginRenderPass(encoder, &desc);
        }

        private static RenderPassEncoder* BeginColorDepthPass(
            IWebGpuApi wgpu,
            CommandEncoder* encoder,
            GpuTexture colorTexture,
            GpuTexture? msaaColorTexture,
            GpuTexture depthTexture,
            bool clearColor,
            Vector4 clearColorValue,
            bool clearDepth,
            bool storeMsaaColor,
            bool clearStencil = false)
        {
            var colorAttachment = new RenderPassColorAttachment
            {
                View = msaaColorTexture != null ? msaaColorTexture.ViewPtr : colorTexture.ViewPtr,
                ResolveTarget = msaaColorTexture != null ? colorTexture.ViewPtr : null,
                LoadOp = clearColor ? LoadOp.Clear : LoadOp.Load,
                StoreOp = msaaColorTexture != null
                    ? (storeMsaaColor ? StoreOp.Store : StoreOp.Discard)
                    : StoreOp.Store,
                ClearValue = new WgpuColor
                {
                    R = clearColorValue.X,
                    G = clearColorValue.Y,
                    B = clearColorValue.Z,
                    A = clearColorValue.W,
                },
            };
            var depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = depthTexture.ViewPtr,
                DepthLoadOp = clearDepth ? LoadOp.Clear : LoadOp.Load,
                DepthStoreOp = StoreOp.Store,
                DepthClearValue = 1.0f,
                DepthReadOnly = false,
                StencilLoadOp = (clearDepth || clearStencil) ? LoadOp.Clear : LoadOp.Load,
                StencilStoreOp = StoreOp.Store,
                StencilClearValue = 0,
                StencilReadOnly = false,
            };
            var desc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment,
                DepthStencilAttachment = &depthAttachment,
            };
            return wgpu.CommandEncoderBeginRenderPass(encoder, &desc);
        }

        private void EnsureBuffer(
            ref GpuBuffer? buffer,
            uint requiredBytes,
            BufferUsage usage,
            string label,
            ref int generationToReset)
        {
            uint aligned = Math.Max(16u, (requiredBytes + 15u) & ~15u);
            if (buffer != null && buffer.Size >= aligned)
            {
                return;
            }
            buffer?.Dispose();
            uint alloc = aligned <= uint.MaxValue / 2 ? aligned * 2u : aligned;
            buffer = new GpuBuffer(_context!, alloc, usage, label);
            generationToReset = -1;
        }

        private static BindGroupEntry BufferEntry(uint binding, GpuBuffer buffer, ulong size = 0) => new()
        {
            Binding = binding,
            Buffer = buffer.BufferPtr,
            Offset = 0,
            Size = size == 0 ? buffer.Size : size,
        };

        private static BindGroupLayoutEntry BufferLayoutEntry(
            uint binding,
            ShaderStage visibility,
            BufferBindingType type,
            bool hasDynamicOffset) => new()
        {
            Binding = binding,
            Visibility = visibility,
            Buffer = new BufferBindingLayout
            {
                Type = type,
                HasDynamicOffset = hasDynamicOffset,
                MinBindingSize = 0,
            },
        };

        private static BindGroupLayoutEntry TextureLayoutEntry(
            uint binding,
            ShaderStage visibility,
            TextureSampleType sampleType,
            TextureViewDimension dimension,
            bool multisampled) => new()
        {
            Binding = binding,
            Visibility = visibility,
            Texture = new TextureBindingLayout
            {
                SampleType = sampleType,
                ViewDimension = dimension,
                Multisampled = multisampled,
            },
        };

        private static PipelineLayout* CreatePipelineLayout(IWebGpuApi wgpu, Device* device, BindGroupLayout* l0)
        {
            var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &l0 };
            return wgpu.DeviceCreatePipelineLayout(device, &desc);
        }

        private static PipelineLayout* CreatePipelineLayout(IWebGpuApi wgpu, Device* device, BindGroupLayout* l0, BindGroupLayout* l1)
        {
            var arr = stackalloc BindGroupLayout*[2];
            arr[0] = l0;
            arr[1] = l1;
            var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 2, BindGroupLayouts = arr };
            return wgpu.DeviceCreatePipelineLayout(device, &desc);
        }

        private static PipelineLayout* CreatePipelineLayout(IWebGpuApi wgpu, Device* device, BindGroupLayout* l0, BindGroupLayout* l1, BindGroupLayout* l2)
        {
            var arr = stackalloc BindGroupLayout*[3];
            arr[0] = l0;
            arr[1] = l1;
            arr[2] = l2;
            var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 3, BindGroupLayouts = arr };
            return wgpu.DeviceCreatePipelineLayout(device, &desc);
        }

        private static CommandEncoder* CreateCommandEncoder(IWebGpuApi wgpu, Device* device, string label)
        {
            var ptr = SilkMarshal.StringToPtr(label);
            try
            {
                var desc = new CommandEncoderDescriptor { Label = (byte*)ptr };
                return wgpu.DeviceCreateCommandEncoder(device, &desc);
            }
            finally
            {
                SilkMarshal.Free(ptr);
            }
        }

        private static CommandBuffer* FinishCommandEncoder(IWebGpuApi wgpu, CommandEncoder* encoder, string label)
        {
            var ptr = SilkMarshal.StringToPtr(label);
            try
            {
                var desc = new CommandBufferDescriptor { Label = (byte*)ptr };
                return wgpu.CommandEncoderFinish(encoder, &desc);
            }
            finally
            {
                SilkMarshal.Free(ptr);
            }
        }

        private static GpuCadPbrMaterial CreateDefaultGpuMaterial() => new()
        {
            BaseColorFactor = new Vector4(0.75f, 0.77f, 0.80f, 1.0f),
            EmissiveFactorStrength = new Vector4(0f, 0f, 0f, 1f),
            PbrParams = new Vector4(0.15f, 0.45f, 1.0f, 1.0f),
            ExtraParams = new Vector4(0.5f, 1.5f, 0.0f, 0.1f),
            BaseColorLayer = -1,
            MetallicRoughnessLayer = -1,
            NormalLayer = -1,
            OcclusionLayer = -1,
            EmissiveLayer = -1,
            AlphaMode = 0,
            MaterialFlags = 0,
            TexCoordSets = 0,
            BaseColorUvTransform = new Vector4(0f, 0f, 1f, 1f),
            MetallicRoughnessUvTransform = new Vector4(0f, 0f, 1f, 1f),
            NormalUvTransform = new Vector4(0f, 0f, 1f, 1f),
            OcclusionUvTransform = new Vector4(0f, 0f, 1f, 1f),
            EmissiveUvTransform = new Vector4(0f, 0f, 1f, 1f),
            UvRotations = Vector4.Zero,
        };

        private static Vector4 PackUvTransform(CadTextureUvTransform t) =>
            new(t.Offset.X, t.Offset.Y, t.Scale.X == 0f ? 1f : t.Scale.X, t.Scale.Y == 0f ? 1f : t.Scale.Y);

        private static bool HasAnyClippingFlag(List<CadClippingPlane> planes, CadSectionPlaneFlags flag)
        {
            int count = Math.Min(planes.Count, 8);
            for (int i = 0; i < count; i++)
            {
                if (planes[i].Flags.HasFlag(CadSectionPlaneFlags.Enabled) && planes[i].Flags.HasFlag(flag))
                {
                    return true;
                }
            }
            return false;
        }

        private static int CountEnabledClippingPlanes(List<CadClippingPlane> planes)
        {
            int count = Math.Min(planes.Count, 8);
            int enabled = 0;
            for (int i = 0; i < count; i++)
            {
                if (planes[i].Flags.HasFlag(CadSectionPlaneFlags.Enabled))
                {
                    enabled++;
                }
            }
            return enabled;
        }

        private static List<int> CollectStencilCapPlanes(List<CadClippingPlane> planes)
        {
            var list = new List<int>();
            int count = Math.Min(planes.Count, 8);
            for (int i = 0; i < count; i++)
            {
                if (planes[i].Flags.HasFlag(CadSectionPlaneFlags.Enabled) &&
                    planes[i].Flags.HasFlag(CadSectionPlaneFlags.StencilCap))
                {
                    list.Add(i);
                }
            }
            return list;
        }

        private static int BitOperationsLog2(uint value)
        {
            int log = 0;
            while (value > 1u)
            {
                value >>= 1;
                log++;
            }
            return log;
        }

        public void Dispose()
        {
            for (int i = 0; i < _viewportStates.Count; i++)
            {
                _viewportStates[i].Dispose();
            }
            _viewportStates.Clear();

            if (_context != null && !_context.IsDisposed)
            {
                IWebGpuApi wgpu = _context.Api;
                for (int i = 0; i < _pendingCommandBuffers.Count; i++)
                {
                    wgpu.CommandBufferRelease((CommandBuffer*)_pendingCommandBuffers[i]);
                }
                _pendingCommandBuffers.Clear();

                ReleaseColorFormatRenderPipelines(wgpu);
                ReleaseRenderPipeline(wgpu, ref _depthPrepassSingle);
                ReleaseRenderPipeline(wgpu, ref _depthPrepassMsaa);
                ReleaseRenderPipeline(wgpu, ref _depthPrepassDoubleSidedSingle);
                ReleaseRenderPipeline(wgpu, ref _depthPrepassDoubleSidedMsaa);
                ReleaseRenderPipeline(wgpu, ref _oitAccumSingle);
                ReleaseRenderPipeline(wgpu, ref _oitAccumMsaa);

                if (_textureArrayBindGroup != null) { wgpu.BindGroupRelease(_textureArrayBindGroup); _textureArrayBindGroup = null; }

                ReleasePipelineLayout(wgpu, ref _cullPipelineLayout);
                ReleasePipelineLayout(wgpu, ref _hizCopyDepthLayout);
                ReleasePipelineLayout(wgpu, ref _hizCopyDepthMsaaLayout);
                ReleasePipelineLayout(wgpu, ref _hizDownsampleLayout);
                ReleasePipelineLayout(wgpu, ref _surfacePipelineLayout);
                ReleasePipelineLayout(wgpu, ref _wireframePipelineLayout);
                ReleasePipelineLayout(wgpu, ref _edgePipelineLayout);
                ReleasePipelineLayout(wgpu, ref _oitCompositeSinglePipelineLayout);
                ReleasePipelineLayout(wgpu, ref _oitCompositeMsaaPipelineLayout);

                ReleaseBindGroupLayout(wgpu, ref _cullBindGroupLayout);
                ReleaseBindGroupLayout(wgpu, ref _hizDstLayout);
                ReleaseBindGroupLayout(wgpu, ref _hizSrcDepth2DLayout);
                ReleaseBindGroupLayout(wgpu, ref _hizSrcDepthMsaaLayout);
                ReleaseBindGroupLayout(wgpu, ref _hizSrcMipLayout);
                ReleaseBindGroupLayout(wgpu, ref _surfaceSceneLayout);
                ReleaseBindGroupLayout(wgpu, ref _surfaceTextureArrayLayout);
                ReleaseBindGroupLayout(wgpu, ref _batchDrawLayout);
                ReleaseBindGroupLayout(wgpu, ref _wireframeLayout);
                ReleaseBindGroupLayout(wgpu, ref _edgeLayout);
                ReleaseBindGroupLayout(wgpu, ref _oitCompositeSingleLayout);
                ReleaseBindGroupLayout(wgpu, ref _oitCompositeMsaaLayout);
            }

            _textureArrayPool?.Dispose();
            _textureArrayPool = null;
            _pendingReadbacks.Clear();
        }

        private void ReleaseColorFormatRenderPipelines(IWebGpuApi wgpu)
        {
            ReleaseRenderPipeline(wgpu, ref _opaqueBackCullSingle);
            ReleaseRenderPipeline(wgpu, ref _opaqueBackCullMsaa);
            ReleaseRenderPipeline(wgpu, ref _opaqueDoubleSidedSingle);
            ReleaseRenderPipeline(wgpu, ref _opaqueDoubleSidedMsaa);
            ReleaseRenderPipeline(wgpu, ref _alphaBlendSingle);
            ReleaseRenderPipeline(wgpu, ref _alphaBlendMsaa);
            ReleaseRenderPipeline(wgpu, ref _sectionStencilSingle);
            ReleaseRenderPipeline(wgpu, ref _sectionStencilMsaa);
            ReleaseRenderPipeline(wgpu, ref _sectionCapSingle);
            ReleaseRenderPipeline(wgpu, ref _sectionCapMsaa);
            ReleaseRenderPipeline(wgpu, ref _oitCompositeSingle);
            ReleaseRenderPipeline(wgpu, ref _oitCompositeMsaa);
            ReleaseRenderPipeline(wgpu, ref _wireframeSingle);
            ReleaseRenderPipeline(wgpu, ref _wireframeMsaa);
            ReleaseRenderPipeline(wgpu, ref _edgeVisibleSingle);
            ReleaseRenderPipeline(wgpu, ref _edgeVisibleMsaa);
            ReleaseRenderPipeline(wgpu, ref _edgeOccludedSingle);
            ReleaseRenderPipeline(wgpu, ref _edgeOccludedMsaa);
            ReleaseRenderPipeline(wgpu, ref _edgeHighlightSingle);
            ReleaseRenderPipeline(wgpu, ref _edgeHighlightMsaa);
            ReleaseRenderPipeline(wgpu, ref _edgeHighlightXRaySingle);
            ReleaseRenderPipeline(wgpu, ref _edgeHighlightXRayMsaa);
        }

        private static void ReleaseRenderPipeline(IWebGpuApi wgpu, ref RenderPipeline* pipeline)
        {
            if (pipeline != null) { wgpu.RenderPipelineRelease(pipeline); pipeline = null; }
        }

        private static void ReleasePipelineLayout(IWebGpuApi wgpu, ref PipelineLayout* layout)
        {
            if (layout != null) { wgpu.PipelineLayoutRelease(layout); layout = null; }
        }

        private static void ReleaseBindGroupLayout(IWebGpuApi wgpu, ref BindGroupLayout* layout)
        {
            if (layout != null) { wgpu.BindGroupLayoutRelease(layout); layout = null; }
        }
    }
}
