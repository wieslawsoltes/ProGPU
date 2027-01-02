using System.Numerics;
using System.Text.Json;
using ProGPU.Backend;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using Xunit;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace ProGPU.Backend.Tests;

public unsafe sealed class FrameCaptureProfilerTests
{
    private sealed class MockTimestampWebGpuApi :
        IWebGpuApi,
        IWebGpuRenderBundleApi,
        IWebGpuRenderPassExtendedApi,
        IWebGpuTimestampQueryApi
    {
        private nuint _nextHandle = 0x1000;
        public int QuerySetsCreated { get; private set; }
        public int QuerySetsResolved { get; private set; }
        public uint LastResolvedFirstQuery { get; private set; }
        public uint LastResolvedQueryCount { get; private set; }
        public int RenderPassesWithTimestamps { get; private set; }
        public int ComputePassesWithTimestamps { get; private set; }
        public int BufferCopies { get; private set; }

        private nuint Alloc() => _nextHandle += 0x10;

        public BindGroup* DeviceCreateBindGroup(Device* device, BindGroupDescriptor* descriptor) => (BindGroup*)Alloc();
        public BindGroupLayout* DeviceCreateBindGroupLayout(Device* device, BindGroupLayoutDescriptor* descriptor) => (BindGroupLayout*)Alloc();
        public WgpuBuffer* DeviceCreateBuffer(Device* device, BufferDescriptor* descriptor) => (WgpuBuffer*)Alloc();
        public CommandEncoder* DeviceCreateCommandEncoder(Device* device, CommandEncoderDescriptor* descriptor) => (CommandEncoder*)Alloc();
        public ComputePipeline* DeviceCreateComputePipeline(Device* device, ComputePipelineDescriptor* descriptor) => (ComputePipeline*)Alloc();
        public PipelineLayout* DeviceCreatePipelineLayout(Device* device, PipelineLayoutDescriptor* descriptor) => (PipelineLayout*)Alloc();
        public RenderPipeline* DeviceCreateRenderPipeline(Device* device, RenderPipelineDescriptor* descriptor) => (RenderPipeline*)Alloc();
        public Sampler* DeviceCreateSampler(Device* device, SamplerDescriptor* descriptor) => (Sampler*)Alloc();
        public ShaderModule* DeviceCreateShaderModule(Device* device, ShaderModuleDescriptor* descriptor) => (ShaderModule*)Alloc();
        public Texture* DeviceCreateTexture(Device* device, TextureDescriptor* descriptor) => (Texture*)Alloc();
        public TextureView* TextureCreateView(Texture* texture, TextureViewDescriptor* descriptor) => (TextureView*)Alloc();
        public BindGroupLayout* ComputePipelineGetBindGroupLayout(ComputePipeline* computePipeline, uint groupIndex) => (BindGroupLayout*)Alloc();
        public BindGroupLayout* RenderPipelineGetBindGroupLayout(RenderPipeline* renderPipeline, uint groupIndex) => (BindGroupLayout*)Alloc();

        public ComputePassEncoder* CommandEncoderBeginComputePass(CommandEncoder* commandEncoder, ComputePassDescriptor* descriptor)
        {
            if (descriptor != null && descriptor->TimestampWrites != null && descriptor->TimestampWrites->QuerySet != null)
            {
                ComputePassesWithTimestamps++;
            }
            return (ComputePassEncoder*)Alloc();
        }

        public RenderPassEncoder* CommandEncoderBeginRenderPass(CommandEncoder* commandEncoder, RenderPassDescriptor* descriptor)
        {
            if (descriptor != null && descriptor->TimestampWrites != null && descriptor->TimestampWrites->QuerySet != null)
            {
                RenderPassesWithTimestamps++;
            }
            return (RenderPassEncoder*)Alloc();
        }

        public void CommandEncoderCopyBufferToBuffer(CommandEncoder* commandEncoder, WgpuBuffer* source, ulong sourceOffset, WgpuBuffer* destination, ulong destinationOffset, ulong size) =>
            BufferCopies++;
        public void CommandEncoderCopyBufferToTexture(CommandEncoder* commandEncoder, ImageCopyBuffer* source, ImageCopyTexture* destination, Extent3D* copySize) { }
        public void CommandEncoderCopyTextureToBuffer(CommandEncoder* commandEncoder, ImageCopyTexture* source, ImageCopyBuffer* destination, Extent3D* copySize) { }
        public void CommandEncoderCopyTextureToTexture(CommandEncoder* commandEncoder, ImageCopyTexture* source, ImageCopyTexture* destination, Extent3D* copySize) { }
        public CommandBuffer* CommandEncoderFinish(CommandEncoder* commandEncoder, CommandBufferDescriptor* descriptor) => (CommandBuffer*)Alloc();

        public void ComputePassEncoderSetPipeline(ComputePassEncoder* pass, ComputePipeline* pipeline) { }
        public void ComputePassEncoderSetBindGroup(ComputePassEncoder* pass, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) { }
        public void ComputePassEncoderDispatchWorkgroups(ComputePassEncoder* pass, uint x, uint y, uint z) { }
        public void ComputePassEncoderDispatchWorkgroupsIndirect(ComputePassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset) { }
        public void ComputePassEncoderEnd(ComputePassEncoder* pass) { }

        public void RenderPassEncoderSetPipeline(RenderPassEncoder* pass, RenderPipeline* pipeline) { }
        public void RenderPassEncoderSetBindGroup(RenderPassEncoder* pass, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) { }
        public void RenderPassEncoderSetVertexBuffer(RenderPassEncoder* pass, uint slot, WgpuBuffer* buffer, ulong offset, ulong size) { }
        public void RenderPassEncoderSetIndexBuffer(RenderPassEncoder* pass, WgpuBuffer* buffer, IndexFormat format, ulong offset, ulong size) { }
        public void RenderPassEncoderSetScissorRect(RenderPassEncoder* pass, uint x, uint y, uint width, uint height) { }
        public void RenderPassEncoderSetStencilReference(RenderPassEncoder* pass, uint reference) { }
        public void RenderPassEncoderSetViewport(RenderPassEncoder* pass, float x, float y, float width, float height, float minDepth, float maxDepth) { }
        public void RenderPassEncoderDraw(RenderPassEncoder* pass, uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance) { }
        public void RenderPassEncoderDrawIndexed(RenderPassEncoder* pass, uint indexCount, uint instanceCount, uint firstIndex, int baseVertex, uint firstInstance) { }
        public void RenderPassEncoderEnd(RenderPassEncoder* pass) { }

        public void QueueWriteBuffer(Queue* queue, WgpuBuffer* buffer, ulong bufferOffset, void* data, nuint size) { }
        public void QueueWriteTexture(Queue* queue, ImageCopyTexture* destination, void* data, nuint dataSize, TextureDataLayout* dataLayout, Extent3D* writeSize) { }
        public void QueueSubmit(Queue* queue, nuint commandCount, CommandBuffer** commands) { }

        public void BufferMapAsync(WgpuBuffer* buffer, MapMode mode, nuint offset, nuint size, PfnBufferMapCallback callback, void* userData) { }
        public Task<BufferMapAsyncStatus> BufferMapAsyncTask(WgpuBuffer* buffer, MapMode mode, nuint offset, nuint size) => Task.FromResult(BufferMapAsyncStatus.Success);
        public void* BufferGetMappedRange(WgpuBuffer* buffer, nuint offset, nuint size) => null;
        public void* BufferGetConstMappedRange(WgpuBuffer* buffer, nuint offset, nuint size) => null;
        public void BufferUnmap(WgpuBuffer* buffer) { }
        public void BufferDestroy(WgpuBuffer* buffer) { }

        public void SurfaceGetCurrentTexture(Surface* surface, SurfaceTexture* surfaceTexture) { }
        public void SurfacePresent(Surface* surface) { }
        public void SurfaceRelease(Surface* surface) { }

        public void BindGroupRelease(BindGroup* value) { }
        public void BindGroupLayoutRelease(BindGroupLayout* value) { }
        public void BufferRelease(WgpuBuffer* value) { }
        public void CommandBufferRelease(CommandBuffer* value) { }
        public void CommandEncoderRelease(CommandEncoder* value) { }
        public void ComputePassEncoderRelease(ComputePassEncoder* value) { }
        public void ComputePipelineRelease(ComputePipeline* value) { }
        public void PipelineLayoutRelease(PipelineLayout* value) { }
        public void RenderPassEncoderRelease(RenderPassEncoder* value) { }
        public void RenderPipelineRelease(RenderPipeline* value) { }
        public void SamplerRelease(Sampler* value) { }
        public void ShaderModuleRelease(ShaderModule* value) { }
        public void TextureDestroy(Texture* value) { }
        public void TextureRelease(Texture* value) { }
        public void TextureViewRelease(TextureView* value) { }

        public RenderBundleEncoder* DeviceCreateRenderBundleEncoder(Device* device, RenderBundleEncoderDescriptor* descriptor) => (RenderBundleEncoder*)Alloc();
        public void RenderBundleEncoderSetPipeline(RenderBundleEncoder* encoder, RenderPipeline* pipeline) { }
        public void RenderBundleEncoderSetBindGroup(RenderBundleEncoder* encoder, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) { }
        public void RenderBundleEncoderSetVertexBuffer(RenderBundleEncoder* encoder, uint slot, WgpuBuffer* buffer, ulong offset, ulong size) { }
        public void RenderBundleEncoderSetIndexBuffer(RenderBundleEncoder* encoder, WgpuBuffer* buffer, IndexFormat format, ulong offset, ulong size) { }
        public void RenderBundleEncoderDraw(RenderBundleEncoder* encoder, uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance) { }
        public void RenderBundleEncoderDrawIndexed(RenderBundleEncoder* encoder, uint indexCount, uint instanceCount, uint firstIndex, int baseVertex, uint firstInstance) { }
        public RenderBundle* RenderBundleEncoderFinish(RenderBundleEncoder* encoder, RenderBundleDescriptor* descriptor) => (RenderBundle*)Alloc();
        public void RenderBundleEncoderRelease(RenderBundleEncoder* encoder) { }
        public void RenderPassEncoderExecuteBundles(RenderPassEncoder* pass, nuint bundleCount, RenderBundle** bundles) { }
        public void RenderBundleRelease(RenderBundle* bundle) { }

        public void RenderPassEncoderSetBlendConstant(RenderPassEncoder* pass, Color* color) { }
        public void RenderPassEncoderDrawIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset) { }
        public void RenderPassEncoderDrawIndexedIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset) { }

        public QuerySet* DeviceCreateQuerySet(Device* device, QuerySetDescriptor* descriptor)
        {
            QuerySetsCreated++;
            return (QuerySet*)Alloc();
        }

        public void CommandEncoderResolveQuerySet(
            CommandEncoder* commandEncoder,
            QuerySet* querySet,
            uint firstQuery,
            uint queryCount,
            WgpuBuffer* destination,
            ulong destinationOffset)
        {
            QuerySetsResolved++;
            LastResolvedFirstQuery = firstQuery;
            LastResolvedQueryCount = queryCount;
        }

        public void QuerySetDestroy(QuerySet* querySet) { }
        public void QuerySetRelease(QuerySet* querySet) { }
    }

    [Fact]
    public void FrameCaptureWebGpuApi_InjectsTimestamps_TracksMemory_AndEncodesPgfc()
    {
        var mockApi = new MockTimestampWebGpuApi();
        var budget = new FrameMemoryBudgetPolicy(
            MaxGpuBytes: 16UL * 1024UL * 1024UL,
            MaxStagingBytes: 4UL * 1024UL * 1024UL,
            SuspendTargetBytes: 4UL * 1024UL * 1024UL,
            MaxFrameGpuDurationNs: 16_000_000UL,
            MaxOverdrawDepth: 6u,
            MaxMeanOverdrawMilli: 4000u);

        using var profiler = new FrameGraphProfiler(maxProfiledPasses: 32, budgetPolicy: budget);
        var fakeDevice = (Device*)0x5000;
        var decorated = profiler.CreateApiDecorator(mockApi, fakeDevice, supportsTimestampQuery: true, timestampPeriodNs: 10.0f);
        Assert.Equal(1, mockApi.QuerySetsCreated);
        Assert.True(profiler.HasHardwareTimestamps);

        // Allocate GPU buffer and 2D RGBA8 texture with 2 mip levels (64x64 + 32x32)*4 = 20480 B.
        var bufDesc = new BufferDescriptor { Size = 65536, Usage = BufferUsage.Vertex | BufferUsage.CopyDst };
        var vertexBuf = decorated.DeviceCreateBuffer(fakeDevice, &bufDesc);
        var texDesc = new TextureDescriptor
        {
            Dimension = TextureDimension.Dimension2D,
            Format = TextureFormat.Rgba8Unorm,
            MipLevelCount = 2,
            SampleCount = 1,
            Size = new Extent3D(64, 64, 1),
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst
        };
        var atlasTex = decorated.DeviceCreateTexture(fakeDevice, &texDesc);

        Assert.Equal(65536UL, profiler.OwnedBufferBytes);
        Assert.Equal(20480UL, profiler.OwnedTextureBytes);

        byte[] sampleStream = [0x50, 0x47, 0x53, 0x31, 1, 0, 0, 0, 4, 3, 2, 1, 42, 0, 0, 0];
        profiler.BeginFrame(frameIndex: 7, viewportWidth: 16, viewportHeight: 16, dpiScale: 2.0f, targetFormat: 1u, commandStream: sampleStream);

        byte uploadData = 0xAB;
        decorated.QueueWriteBuffer((Queue*)0x6000, vertexBuf, 0, &uploadData, 4096);

        var encDesc = new CommandEncoderDescriptor();
        var encoder = decorated.DeviceCreateCommandEncoder(fakeDevice, &encDesc);

        var computeLabel = SilkMarshal.StringToPtr("ProGPU::GlyphRasterCompute");
        var cPassDesc = new ComputePassDescriptor { Label = (byte*)computeLabel };
        var cPass = decorated.CommandEncoderBeginComputePass(encoder, &cPassDesc);
        decorated.ComputePassEncoderDispatchWorkgroups(cPass, 8, 4, 1);
        decorated.ComputePassEncoderEnd(cPass);
        SilkMarshal.Free(computeLabel);

        var renderLabel = SilkMarshal.StringToPtr("ProGPU::MainRenderPass");
        var rPassDesc = new RenderPassDescriptor { Label = (byte*)renderLabel };
        var rPass = decorated.CommandEncoderBeginRenderPass(encoder, &rPassDesc);
        decorated.RenderPassEncoderDrawIndexed(rPass, 12, 2, 0, 0, 0);
        decorated.RenderPassEncoderEnd(rPass);
        SilkMarshal.Free(renderLabel);

        var cbDesc = new CommandBufferDescriptor();
        var cb = decorated.CommandEncoderFinish(encoder, &cbDesc);
        Assert.NotEqual((nuint)0, (nuint)cb);

        Assert.Equal(1, mockApi.ComputePassesWithTimestamps);
        Assert.Equal(1, mockApi.RenderPassesWithTimestamps);
        Assert.Equal(1, mockApi.QuerySetsResolved);
        Assert.Equal(0u, mockApi.LastResolvedFirstQuery);
        Assert.Equal(4u, mockApi.LastResolvedQueryCount);
        Assert.Equal(1, mockApi.BufferCopies);

        // Apply resolved GPU timestamps: pass 0 = 150 ticks (1500 ns), pass 1 = 420 ticks (4200 ns).
        profiler.ApplyResolvedTimestamps([1000UL, 1150UL, 2000UL, 2420UL], timestampPeriodNs: 10.0f);

        profiler.RecordDrawOverdrawBoxes([
            new FrameOverdrawBoxRecord(0, 0, 8, 8, Weight: 1, PassIndex: 1),
            new FrameOverdrawBoxRecord(4, 4, 12, 12, Weight: 2, PassIndex: 1)
        ]);

        var capture = profiler.EndFrame(
            framebufferHash: 0x1122334455667788UL,
            textProofDigest: 0xAABBCCDDEEFF0011UL,
            geometryProofDigest: 0x9988776655443322UL);

        Assert.Equal(2, capture.Passes.Count);
        Assert.Equal(FramePassKind.Compute, capture.Passes[0].Kind);
        Assert.Equal(1500UL, capture.Passes[0].GpuDurationNs);
        Assert.Equal(1u, capture.Passes[0].DispatchCalls);
        Assert.Equal(32u, capture.Passes[0].PrimitiveCount);

        Assert.Equal(FramePassKind.Render, capture.Passes[1].Kind);
        Assert.Equal(4200UL, capture.Passes[1].GpuDurationNs);
        Assert.Equal(1u, capture.Passes[1].DrawCalls);
        Assert.Equal(24u, capture.Passes[1].PrimitiveCount);
        Assert.Equal(5700UL, capture.TotalGpuDurationNs);

        var odStats = capture.ComputeOverdrawStats();
        Assert.Equal(112u, odStats.CoveredPixels); // 64 + 64 - 16 overlap
        Assert.Equal(3u, odStats.MaxOverdraw);     // 1 + 2 in 4x4 overlap
        Assert.Equal(16u, odStats.Bucket3);        // 4x4 overlap pixels have count 3

        // Binary PGFC encode -> decode round-trip.
        byte[] encoded = FrameCaptureArchive.Encode(capture);
        var decoded = FrameCaptureArchive.Decode(encoded);
        Assert.Equal(capture.FrameIndex, decoded.FrameIndex);
        Assert.Equal(capture.Trailer.ArchiveChecksum, decoded.Trailer.ArchiveChecksum);
        Assert.Equal(capture.Trailer.PassGraphHash, decoded.Trailer.PassGraphHash);
        Assert.Equal(capture.Trailer.OverdrawHash, decoded.Trailer.OverdrawHash);
        Assert.Equal(capture.Trailer.CommandStreamHash, decoded.Trailer.CommandStreamHash);
        Assert.Equal(capture.Passes.Count, decoded.Passes.Count);
        Assert.Equal("ProGPU::GlyphRasterCompute", decoded.Passes[0].Label);
        Assert.Equal("ProGPU::MainRenderPass", decoded.Passes[1].Label);

        // Chrome trace JSON parses cleanly.
        string traceJson = FrameCaptureArchive.ExportChromeTraceJson(decoded);
        using var jsonDoc = JsonDocument.Parse(traceJson);
        Assert.Equal(2, jsonDoc.RootElement.GetProperty("traceEvents").GetArrayLength());

        // Release tracked resources and verify live GPU bytes drop back to zero.
        decorated.BufferRelease(vertexBuf);
        decorated.TextureRelease(atlasTex);
        Assert.Equal(0UL, profiler.OwnedBufferBytes);
        Assert.Equal(0UL, profiler.OwnedTextureBytes);
        Assert.Equal(65536UL + 20480UL, profiler.PeakGpuBytes);
    }

    [Fact]
    public void DeterministicReplayVerifier_IgnoresTimingJitter_AndFailsClosedOnRegressions()
    {
        byte[] stream = [0x50, 0x47, 0x53, 0x31, 1, 0, 0, 0];
        var boxes = new[] { new FrameOverdrawBoxRecord(0, 0, 4, 4, Weight: 2) };
        byte[] overdraw = FrameCaptureArchive.RasterizeOverdrawGrid(8, 8, boxes);
        var stats = FrameCaptureArchive.SummarizeOverdrawGrid(8, 8, overdraw);
        var policy = new FrameMemoryBudgetPolicy(MaxGpuBytes: 1_000_000, MaxStagingBytes: 256_000, MaxOverdrawDepth: 4);

        FrameGraphCapture MakeCapture(ulong gpuNs, ulong texBytes, byte[] odGrid, ulong textDigest, ulong geomDigest)
        {
            var passes = new[]
            {
                new FramePassRecord(0, FramePassKind.Render, FrameCaptureArchive.NoParentPass, 3, 0, 18, 0, 1, 100, 100 + gpuNs, gpuNs, 500, "MainPass")
            };
            var mem = FrameCaptureArchive.EvaluateMemoryBudget(policy, 4096, texBytes, 1024, 4096 + texBytes, 1, 1, gpuNs, stats, 1.0f);
            var trailer = new FrameDeterminismTrailer(
                FrameCaptureArchive.ComputeFnv1a64(stream),
                FrameCaptureArchive.ComputePassGraphHash(passes),
                FrameCaptureArchive.ComputeOverdrawHash(8, 8, odGrid),
                0xCAFEBABEUL,
                textDigest,
                geomDigest,
                FrameReplayGateFlags.None,
                0UL);
            return FrameCaptureArchive.Decode(FrameCaptureArchive.Encode(
                new FrameGraphCapture(1, 8, 8, 1.0f, 1u, FrameCaptureFlags.HasCommandStream | FrameCaptureFlags.HasOverdrawHeatmap, passes, mem, stream, 8, 8, odGrid, trailer)));
        }

        var baseline = MakeCapture(gpuNs: 2000, texBytes: 16384, odGrid: overdraw, textDigest: 0x111UL, geomDigest: 0x222UL);
        var replayFaster = MakeCapture(gpuNs: 1200, texBytes: 16384, odGrid: overdraw, textDigest: 0x111UL, geomDigest: 0x222UL);

        var okReport = FrameCaptureArchive.VerifyDeterministicReplay(baseline, replayFaster, policy, requireFormalAttestation: true);
        Assert.True(okReport.Passed, okReport.FailureSummary);
        Assert.True(okReport.CommandStreamMatched);
        Assert.True(okReport.PassGraphMatched);
        Assert.True(okReport.OverdrawMatched);
        Assert.True(okReport.TextProofAttested);
        Assert.True(okReport.GeometryProofAttested);

        // Tampered overdraw grid must fail closed.
        byte[] driftedOverdraw = (byte[])overdraw.Clone();
        driftedOverdraw[0] = 5;
        var replayDrift = MakeCapture(gpuNs: 1200, texBytes: 16384, odGrid: driftedOverdraw, textDigest: 0x111UL, geomDigest: 0x222UL);
        var failOverdraw = FrameCaptureArchive.VerifyDeterministicReplay(baseline, replayDrift, policy, requireFormalAttestation: true);
        Assert.False(failOverdraw.Passed);
        Assert.False(failOverdraw.OverdrawMatched);

        // Memory budget breach must fail closed.
        var replayOom = MakeCapture(gpuNs: 1200, texBytes: 2_000_000, odGrid: overdraw, textDigest: 0x111UL, geomDigest: 0x222UL);
        var failOom = FrameCaptureArchive.VerifyDeterministicReplay(baseline, replayOom, policy, requireFormalAttestation: true);
        Assert.False(failOom.Passed);
        Assert.True(failOom.BudgetViolations.HasFlag(FrameMemoryBudgetFlags.GpuBudgetExceeded));

        // Missing formal proof attestation must fail closed when required.
        var replayUnattested = MakeCapture(gpuNs: 1200, texBytes: 16384, odGrid: overdraw, textDigest: 0UL, geomDigest: 0x222UL);
        var failFormal = FrameCaptureArchive.VerifyDeterministicReplay(baseline, replayUnattested, policy, requireFormalAttestation: true);
        Assert.False(failFormal.Passed);
        Assert.False(failFormal.TextProofAttested);
    }

    [Fact]
    public void PgfcArchive_RejectsCorruptedChecksum_AndColorizesOverdrawBuckets()
    {
        var boxes = new[]
        {
            new FrameOverdrawBoxRecord(0, 0, 2, 1, Weight: 1),
            new FrameOverdrawBoxRecord(1, 0, 2, 1, Weight: 7)
        };
        byte[] grid = FrameCaptureArchive.RasterizeOverdrawGrid(3, 1, boxes);
        Assert.Equal([1, 8, 0], grid);
        Assert.Equal(0, FrameCaptureArchive.ClassifyOverdrawBucket(grid[0]));
        Assert.Equal(5, FrameCaptureArchive.ClassifyOverdrawBucket(grid[1]));
        Assert.Equal(-1, FrameCaptureArchive.ClassifyOverdrawBucket(grid[2]));

        byte[] rgba = FrameCaptureArchive.ColorizeOverdrawGridRgba8(3, 1, grid);
        Assert.Equal(12, rgba.Length);
        Assert.True(rgba[3] > 0);   // pixel 0 covered
        Assert.True(rgba[7] > 0);   // pixel 1 saturated at 6+
        Assert.Equal(0, rgba[11]);  // pixel 2 uncovered -> transparent

        var stats = FrameCaptureArchive.SummarizeOverdrawGrid(3, 1, grid);
        var mem = FrameCaptureArchive.EvaluateMemoryBudget(default, 0, 0, 0, 0, 0, 0, 0, stats, 1.0f);
        var trailer = new FrameDeterminismTrailer(0, 0, 0, 0, 0, 0, FrameReplayGateFlags.None, 0);
        var capture = new FrameGraphCapture(0, 3, 1, 1.0f, 0, FrameCaptureFlags.HasOverdrawHeatmap, Array.Empty<FramePassRecord>(), mem, Array.Empty<byte>(), 3, 1, grid, trailer);

        byte[] bytes = FrameCaptureArchive.Encode(capture);
        bytes[16] ^= 0xFF; // flip frameIndex byte
        Assert.Throws<InvalidDataException>(() => FrameCaptureArchive.Decode(bytes));
    }

    [Fact]
    public void CrossLanguageCanonicalPgfcArchive_MatchesCppAndRustByteForByte()
    {
        var policy = new FrameMemoryBudgetPolicy(
            MaxGpuBytes: 16UL * 1024UL * 1024UL,
            MaxStagingBytes: 4UL * 1024UL * 1024UL,
            SuspendTargetBytes: 4UL * 1024UL * 1024UL,
            MaxFrameGpuDurationNs: 16_000_000UL,
            MaxOverdrawDepth: 6u,
            MaxMeanOverdrawMilli: 4000u);

        var boxes = new[]
        {
            new FrameOverdrawBoxRecord(0, 0, 8, 8, Weight: 1, PassIndex: 1, Flags: 1),
            new FrameOverdrawBoxRecord(4, 4, 12, 12, Weight: 2, PassIndex: 1, Flags: 1)
        };
        byte[] grid = FrameCaptureArchive.RasterizeOverdrawGrid(16, 16, boxes);
        var stats = FrameCaptureArchive.SummarizeOverdrawGrid(16, 16, grid);
        var mem = FrameCaptureArchive.EvaluateMemoryBudget(
            policy,
            ownedBufferBytes: 65_536UL,
            ownedTextureBytes: 20_480UL,
            stagingUploadBytes: 4_096UL,
            peakGpuBytes: 86_016UL,
            ownedBufferCount: 1u,
            ownedTextureCount: 1u,
            totalGpuDurationNs: 5_700UL,
            overdrawStats: stats,
            timestampPeriodNs: 10.0f);

        var passes = new[]
        {
            new FramePassRecord(
                PassIndex: 0u,
                Kind: FramePassKind.Compute,
                ParentPassIndex: FrameCaptureArchive.NoParentPass,
                DrawCalls: 0u,
                DispatchCalls: 1u,
                PrimitiveCount: 32u,
                BeginTimestampSlot: 0u,
                EndTimestampSlot: 1u,
                GpuBeginTicks: 1000UL,
                GpuEndTicks: 1150UL,
                GpuDurationNs: 1500UL,
                CpuEncodeNs: 0UL,
                Label: "ProGPU::GlyphRasterCompute"),
            new FramePassRecord(
                PassIndex: 1u,
                Kind: FramePassKind.Render,
                ParentPassIndex: FrameCaptureArchive.NoParentPass,
                DrawCalls: 1u,
                DispatchCalls: 0u,
                PrimitiveCount: 24u,
                BeginTimestampSlot: 2u,
                EndTimestampSlot: 3u,
                GpuBeginTicks: 2000UL,
                GpuEndTicks: 2420UL,
                GpuDurationNs: 4200UL,
                CpuEncodeNs: 0UL,
                Label: "ProGPU::MainRenderPass")
        };

        byte[] sampleStream = [0x50, 0x47, 0x53, 0x31, 1, 0, 0, 0, 4, 3, 2, 1, 42, 0, 0, 0];
        ulong textDigest = ParseEnvHexOrDefault("PROGPU_PGFC_TEXT_DIGEST", 0xAABBCCDDEEFF0011UL);
        ulong geomDigest = ParseEnvHexOrDefault("PROGPU_PGFC_GEOM_DIGEST", 0x9988776655443322UL);
        var flags = FrameCaptureFlags.HasTimestampQueries
            | FrameCaptureFlags.HasOverdrawHeatmap
            | FrameCaptureFlags.HasCommandStream
            | FrameCaptureFlags.HasFramebufferHash
            | ((textDigest != 0UL && geomDigest != 0UL) ? FrameCaptureFlags.HasFormalAttestation : FrameCaptureFlags.None);
        var gateFlags = FrameReplayGateFlags.MemoryBudgetPassed
            | (textDigest != 0UL ? FrameReplayGateFlags.TextProofAttested : FrameReplayGateFlags.None)
            | (geomDigest != 0UL ? FrameReplayGateFlags.GeometryProofAttested : FrameReplayGateFlags.None);

        var draft = new FrameGraphCapture(
            7UL,
            16u,
            16u,
            2.0f,
            1u,
            flags,
            passes,
            mem,
            sampleStream,
            16u,
            16u,
            grid,
            new FrameDeterminismTrailer(0UL, 0UL, 0UL, 0x1122334455667788UL, textDigest, geomDigest, gateFlags, 0UL));

        byte[] encoded = FrameCaptureArchive.Encode(draft);
        var decoded = FrameCaptureArchive.Decode(encoded);
        Assert.Equal(664, encoded.Length);
        Assert.Equal(0xb53b732fc494a3b3UL, decoded.Trailer.CommandStreamHash);
        Assert.Equal(0x0d75f7b90cf6ede9UL, decoded.Trailer.PassGraphHash);
        Assert.Equal(0xc72b7785f8f1d2e5UL, decoded.Trailer.OverdrawHash);
        if (textDigest == 0xAABBCCDDEEFF0011UL && geomDigest == 0x9988776655443322UL)
        {
            Assert.Equal(0xaf89b4960df8c894UL, decoded.Trailer.ArchiveChecksum);
        }

        string? emitPath = Environment.GetEnvironmentVariable("PROGPU_PGFC_EMIT_CANONICAL_PATH");
        if (!string.IsNullOrWhiteSpace(emitPath))
        {
            File.WriteAllBytes(emitPath, encoded);
        }
    }

    private static ulong ParseEnvHexOrDefault(string name, ulong fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }
        raw = raw.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return Convert.ToUInt64(raw[2..], 16);
        }
        return Convert.ToUInt64(raw, 10);
    }
}
