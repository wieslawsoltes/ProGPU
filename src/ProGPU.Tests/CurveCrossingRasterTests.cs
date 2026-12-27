using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

// Outlines of CFF fonts consist of nearly straight cubics. Scaled to the font size, their cubic
// term is nothing but rounding, and closed-form roots lost crossings: the winding of a sample row
// stayed open and a thin line went across the glyph, left of its strokes.
public sealed class CurveCrossingRasterTests
{
    private const float Scale = 3f;
    private const uint Width = 40, Height = 100, RowWords = Width / 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphUniform
    {
        public float X, Y, Scale;
        public uint Index, Offset, RowWords, Width, Height;
        public float Phase, AtlasX, AtlasY, Pad;
    }

    [Theory]
    [InlineData("cs_main")]
    [InlineData("cs_main_ordinary")]
    [InlineData("cs_main_single_path")]
    [InlineData("cs_main_cubic_path")]
    public void PathRowsCloseBesideNearlyStraightCubics(string entryPoint)
    {
        var (records, segments, starts) = Outlines(yDown: true);
        var pathRecords = records.Select(record => new GpuPathRecord
        {
            StartSegment = record.StartSegment, SegmentCount = record.SegmentCount,
            MinX = record.MinX, MinY = record.MinY, MaxX = record.MaxX, MaxY = record.MaxY
        }).ToArray();
        var uniforms = pathRecords.Select((_, index) => new PathUniforms
        {
            ScaleX = Scale, ScaleY = Scale, PathIndex = (uint)index, OutputOffsetWords = (uint)index * RowWords * Height,
            OutputRowWords = RowWords, Width = Width, Height = Height, SampleGrid = 8, PathIndexB = uint.MaxValue
        }).ToArray();
        byte[] coverage = Rasterize(Shaders.PathRasterizerShader, entryPoint, MemoryMarshal.AsBytes<PathUniforms>(uniforms).ToArray(),
            perCaseUniform: false, MemoryMarshal.AsBytes<GpuPathRecord>(pathRecords).ToArray(), segments, uniforms.Length);
        AssertClosed(coverage, starts);
    }

    [Fact]
    public void GlyphRowsCloseBesideNearlyStraightCubics()
    {
        var (records, segments, starts) = Outlines(yDown: false);
        var uniforms = records.Select((_, index) => new GlyphUniform
        {
            Scale = Scale, Index = (uint)index, Offset = (uint)index * RowWords * Height,
            RowWords = RowWords, Width = Width, Height = Height
        }).ToArray();
        byte[] coverage = Rasterize(Shaders.GlyphRasterizerShader, "cs_main", MemoryMarshal.AsBytes<GlyphUniform>(uniforms).ToArray(),
            perCaseUniform: true, MemoryMarshal.AsBytes<GpuGlyphRecord>(records).ToArray(), segments, uniforms.Length);
        AssertClosed(coverage, starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CpuGlyphRowsCloseBesideNearlyStraightCubics(bool useSimd)
    {
        var (records, segments, starts) = Outlines(yDown: false);
        byte[] coverage = records.SelectMany(record => GlyphAtlas.RasterizeGlyphCoverageCpu(
            segments, record, 0, 0, Scale, 0f, Width, Height, useSimd)).ToArray();
        AssertClosed(coverage, starts);
    }

    private static void AssertClosed(byte[] coverage, List<float> starts)
    {
        int open = 0;
        for (int index = 0; index < starts.Count; index++)
        {
            ReadOnlySpan<byte> image = coverage.AsSpan(index * (int)(Width * Height), (int)(Width * Height));
            Assert.Contains((byte)255, image.ToArray());
            // Nothing is left of the curve in its rows; the dot that widens the bounds is above them.
            for (int y = 6; y < Height; y++)
                for (int x = 0; x < (int)(starts[index] * Scale) - 1; x++)
                    if (image[y * (int)Width + x] != 0) { open++; break; }
        }
        Assert.Equal(0, open);
    }

    // Quadratics written as cubics in font units, as a font has them, at several sizes and phases.
    private static (GpuGlyphRecord[] Records, GpuSegment[] Segments, List<float> Starts) Outlines(bool yDown)
    {
        List<GpuGlyphRecord> records = [];
        List<GpuSegment> segments = [];
        List<float> starts = [];
        foreach (float em in new[] { 12f, 16f, 24f })
        foreach (float phase in new[] { 0.25f, 0.75f })
        for (int m = -9; m <= 9; m++)
        for (int n = -12; n <= 12; n += 3)
        {
            Vector2 At(float x, float y)
            {
                var point = new Vector2(x * (em / 1000f) + phase, y * (em / 1000f) + 1f - phase);
                return yDown ? point : new Vector2(point.X, -point.Y);
            }
            uint start = (uint)segments.Count;
            const float top = 500f;
            Vector2 a = At(300, top), d = At(480, top + 3 * n);
            segments.Add(new GpuSegment { P0 = a, P1 = At(354, top + 2 * m), P2 = At(414, top + 2 * m + n), P3 = d, SegmentType = 2 });
            AddLines(d, At(480, 900), At(300, 900), a);
            Vector2 dot = At(0, 0);
            AddLines(dot, At(20, 0), At(20, 20), At(0, 20), dot);
            Vector2 low = At(0, yDown ? 0 : 900), high = At(480, yDown ? 900 : 0);
            records.Add(new GpuGlyphRecord
            {
                StartSegment = start, SegmentCount = (uint)segments.Count - start,
                MinX = low.X, MinY = low.Y, MaxX = high.X, MaxY = high.Y
            });
            starts.Add(a.X);
        }
        return (records.ToArray(), segments.ToArray(), starts);

        void AddLines(params Vector2[] points)
        {
            for (int index = 1; index < points.Length; index++)
                segments.Add(new GpuSegment { P0 = points[index - 1], P1 = points[index] });
        }
    }

    private static unsafe byte[] Rasterize(string source, string entryPoint, byte[] uniforms, bool perCaseUniform,
        byte[] records, GpuSegment[] segments, int count)
    {
        Assert.Equal(48 * count, uniforms.Length);
        Assert.Equal(48, Marshal.SizeOf<GpuSegment>());
        using var context = new WgpuContext();
        context.Initialize(null);
        using var cache = new RenderPipelineCache(context);
        var pipeline = cache.GetOrCreateComputePipeline(entryPoint, cache.GetOrCreateShader("CurveCrossing", source), entryPoint);
        var layout = context.Api.ComputePipelineGetBindGroupLayout(pipeline, 0);
        using var recordBuffer = new GpuBuffer(context, (uint)records.Length, BufferUsage.Storage | BufferUsage.CopyDst);
        using var segmentBuffer = new GpuBuffer(context, (uint)segments.Length * 48, BufferUsage.Storage | BufferUsage.CopyDst);
        using var output = new GpuBuffer(context, (uint)count * Width * Height, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc);
        recordBuffer.Write<byte>(records);
        segmentBuffer.Write<GpuSegment>(segments);
        List<GpuBuffer> uniformBuffers = [];
        List<nint> groups = [];
        CommandEncoder* encoder = null;
        CommandBuffer* commands = null;
        try
        {
            var encoderDescriptor = new CommandEncoderDescriptor();
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDescriptor);
            // One pass for all cases: Metal limits the command buffers that are not submitted yet.
            var passDescriptor = new ComputePassDescriptor();
            var pass = context.Api.CommandEncoderBeginComputePass(encoder, &passDescriptor);
            context.Api.ComputePassEncoderSetPipeline(pass, pipeline);
            var entries = stackalloc BindGroupEntry[4];
            int dispatches = perCaseUniform ? count : 1;
            int bytes = uniforms.Length / dispatches;
            for (int index = 0; index < dispatches; index++)
            {
                var uniform = new GpuBuffer(context, (uint)bytes,
                    (perCaseUniform ? BufferUsage.Uniform : BufferUsage.Storage) | BufferUsage.CopyDst);
                uniformBuffers.Add(uniform);
                uniform.Write<byte>(uniforms.AsSpan(index * bytes, bytes));
                entries[0] = new() { Binding = 0, Buffer = uniform.BufferPtr, Size = uniform.Size };
                entries[1] = new() { Binding = 1, Buffer = recordBuffer.BufferPtr, Size = recordBuffer.Size };
                entries[2] = new() { Binding = 2, Buffer = segmentBuffer.BufferPtr, Size = segmentBuffer.Size };
                entries[3] = new() { Binding = 3, Buffer = output.BufferPtr, Size = output.Size };
                var descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 4, Entries = entries };
                var group = context.Api.DeviceCreateBindGroup(context.Device, &descriptor);
                Assert.True(group != null);
                groups.Add((nint)group);
                context.Api.ComputePassEncoderSetBindGroup(pass, 0, group, 0, null);
                context.Api.ComputePassEncoderDispatchWorkgroups(pass, (RowWords + 15) / 16, (Height + 15) / 16,
                    perCaseUniform ? 1u : (uint)count);
            }
            context.Api.ComputePassEncoderEnd(pass);
            context.Api.ComputePassEncoderRelease(pass);
            var commandDescriptor = new CommandBufferDescriptor();
            commands = context.Api.CommandEncoderFinish(encoder, &commandDescriptor);
            context.Submit(1, &commands);
            return output.ReadBytes();
        }
        finally
        {
            context.WaitIdle();
            if (commands != null) context.Api.CommandBufferRelease(commands);
            if (encoder != null) context.Api.CommandEncoderRelease(encoder);
            foreach (nint group in groups) context.Api.BindGroupRelease((BindGroup*)group);
            foreach (var buffer in uniformBuffers) buffer.Dispose();
            if (layout != null) context.Api.BindGroupLayoutRelease(layout);
        }
    }
}
