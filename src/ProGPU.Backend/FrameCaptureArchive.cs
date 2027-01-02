using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// Categorizes each pass node in a captured ProGPU frame graph.
/// Wire values are frozen across C#, Rust, C++, and Lean 4 formal specifications.
/// </summary>
public enum FramePassKind : uint
{
    Render = 1,
    Compute = 2,
    Copy = 3,
    Mask = 4,
    Overdraw = 5,
    Present = 6
}

/// <summary>
/// Bitmask describing which optional diagnostic payloads are present in a PGFC archive.
/// </summary>
[Flags]
public enum FrameCaptureFlags : uint
{
    None = 0,
    HasTimestampQueries = 1u << 0,
    HasOverdrawHeatmap = 1u << 1,
    HasCommandStream = 1u << 2,
    HasFramebufferHash = 1u << 3,
    HasFormalAttestation = 1u << 4
}

/// <summary>
/// Bitmask reporting memory, latency, and overdraw budget violations for a captured frame.
/// </summary>
[Flags]
public enum FrameMemoryBudgetFlags : uint
{
    None = 0,
    GpuBudgetExceeded = 1u << 0,
    StagingBudgetExceeded = 1u << 1,
    PassTimeBudgetExceeded = 1u << 2,
    OverdrawBudgetExceeded = 1u << 3
}

/// <summary>
/// Bitmask certifying which deterministic replay and Lean 4 formal-proof invariants held.
/// </summary>
[Flags]
public enum FrameReplayGateFlags : uint
{
    None = 0,
    CommandStreamMatched = 1u << 0,
    PassGraphMatched = 1u << 1,
    OverdrawMatched = 1u << 2,
    MemoryBudgetPassed = 1u << 3,
    TextProofAttested = 1u << 4,
    GeometryProofAttested = 1u << 5,
    FramebufferMatched = 1u << 6
}

/// <summary>
/// Fixed 64-byte pass telemetry and WebGPU timestamp record stored inside a PGFC archive.
/// </summary>
public readonly record struct FramePassRecord(
    uint PassIndex,
    FramePassKind Kind,
    uint ParentPassIndex,
    uint DrawCalls,
    uint DispatchCalls,
    uint PrimitiveCount,
    uint BeginTimestampSlot,
    uint EndTimestampSlot,
    ulong GpuBeginTicks,
    ulong GpuEndTicks,
    ulong GpuDurationNs,
    ulong CpuEncodeNs,
    string Label);

/// <summary>
/// Configurable memory, GPU pass duration, and overdraw budget thresholds.
/// Zero disables an individual threshold.
/// </summary>
public readonly record struct FrameMemoryBudgetPolicy(
    ulong MaxGpuBytes = 0,
    ulong MaxStagingBytes = 0,
    ulong SuspendTargetBytes = 0,
    ulong MaxFrameGpuDurationNs = 0,
    uint MaxOverdrawDepth = 0,
    uint MaxMeanOverdrawMilli = 0)
{
    public bool IsValid =>
        !(SuspendTargetBytes > 0 && MaxGpuBytes > 0 && SuspendTargetBytes > MaxGpuBytes);
}

/// <summary>
/// Fixed 80-byte memory budget and utilization snapshot recorded for a frame.
/// </summary>
public readonly record struct FrameMemoryBudgetRecord(
    ulong MaxGpuBytes,
    ulong MaxStagingBytes,
    ulong SuspendTargetBytes,
    ulong OwnedBufferBytes,
    ulong OwnedTextureBytes,
    ulong StagingUploadBytes,
    ulong PeakGpuBytes,
    uint OwnedBufferCount,
    uint OwnedTextureCount,
    FrameMemoryBudgetFlags BudgetFlags,
    uint UtilizationBps,
    float TimestampPeriodNs)
{
    public ulong TotalOwnedGpuBytes => FrameCaptureArchive.SaturatingAdd(OwnedBufferBytes, OwnedTextureBytes);

    public bool IsWithinBudget => BudgetFlags == FrameMemoryBudgetFlags.None;
}

/// <summary>
/// Physical pixel draw bounding box fed into both canonical <c>FrameOverdrawAccumulate.wgsl</c>
/// and the deterministic CPU overdraw reference.
/// <c>Flags</c>: <c>0</c> = default active, bit 0 (<c>1</c>) = active, bit 1 (<c>2</c>) = disabled/skip.
/// </summary>
public readonly record struct FrameOverdrawBoxRecord(
    uint MinX,
    uint MinY,
    uint MaxX,
    uint MaxY,
    uint Weight = 1,
    uint PassIndex = 0,
    uint Flags = 1);

/// <summary>
/// Summary statistics of an accumulated per-pixel overdraw map.
/// </summary>
public readonly record struct OverdrawHeatmapStats(
    uint Width,
    uint Height,
    uint CoveredPixels,
    ulong TotalOverdraw,
    uint MaxOverdraw,
    uint MeanOverdrawMilli,
    uint Bucket0,
    uint Bucket1,
    uint Bucket2,
    uint Bucket3,
    uint Bucket4,
    uint Bucket5,
    uint Bucket6Plus)
{
    public ulong TotalPixels => (ulong)Width * Height;
}

/// <summary>
/// Fixed 64-byte deterministic verification and Lean 4 formal proof attestation trailer.
/// </summary>
public readonly record struct FrameDeterminismTrailer(
    ulong CommandStreamHash,
    ulong PassGraphHash,
    ulong OverdrawHash,
    ulong FramebufferHash,
    ulong TextProofDigest,
    ulong GeometryProofDigest,
    FrameReplayGateFlags GateFlags,
    ulong ArchiveChecksum);

/// <summary>
/// Complete cross-platform serializable frame capture containing the pass DAG,
/// WebGPU timestamp durations, memory budget snapshot, batched command stream,
/// overdraw heatmap grid, and Lean 4 formal proof attestation trailer.
/// </summary>
public sealed class FrameGraphCapture
{
    public FrameGraphCapture(
        ulong frameIndex,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        uint targetFormat,
        FrameCaptureFlags flags,
        IReadOnlyList<FramePassRecord> passes,
        FrameMemoryBudgetRecord memoryBudget,
        byte[] commandStream,
        uint overdrawWidth,
        uint overdrawHeight,
        byte[] overdrawGrid,
        FrameDeterminismTrailer trailer)
    {
        ArgumentNullException.ThrowIfNull(passes);
        ArgumentNullException.ThrowIfNull(commandStream);
        ArgumentNullException.ThrowIfNull(overdrawGrid);

        FrameIndex = frameIndex;
        ViewportWidth = viewportWidth;
        ViewportHeight = viewportHeight;
        DpiScale = dpiScale;
        TargetFormat = targetFormat;
        Flags = flags;
        Passes = passes;
        MemoryBudget = memoryBudget;
        CommandStream = commandStream;
        OverdrawWidth = overdrawWidth;
        OverdrawHeight = overdrawHeight;
        OverdrawGrid = overdrawGrid;
        Trailer = trailer;
    }

    public ulong FrameIndex { get; }
    public uint ViewportWidth { get; }
    public uint ViewportHeight { get; }
    public float DpiScale { get; }
    public uint TargetFormat { get; }
    public FrameCaptureFlags Flags { get; }
    public IReadOnlyList<FramePassRecord> Passes { get; }
    public FrameMemoryBudgetRecord MemoryBudget { get; }
    public byte[] CommandStream { get; }
    public uint OverdrawWidth { get; }
    public uint OverdrawHeight { get; }
    public byte[] OverdrawGrid { get; }
    public FrameDeterminismTrailer Trailer { get; }

    public ulong TotalGpuDurationNs
    {
        get
        {
            ulong total = 0;
            for (int i = 0; i < Passes.Count; i++)
            {
                total = FrameCaptureArchive.SaturatingAdd(total, Passes[i].GpuDurationNs);
            }
            return total;
        }
    }

    public ulong TotalCpuEncodeNs
    {
        get
        {
            ulong total = 0;
            for (int i = 0; i < Passes.Count; i++)
            {
                total = FrameCaptureArchive.SaturatingAdd(total, Passes[i].CpuEncodeNs);
            }
            return total;
        }
    }

    public OverdrawHeatmapStats ComputeOverdrawStats() =>
        FrameCaptureArchive.SummarizeOverdrawGrid(OverdrawWidth, OverdrawHeight, OverdrawGrid);
}

/// <summary>
/// Result of comparing a replayed frame capture against a baseline capture and budget/proof gates.
/// </summary>
public readonly record struct FrameReplayVerificationReport(
    bool Passed,
    FrameReplayGateFlags GateFlags,
    FrameMemoryBudgetFlags BudgetViolations,
    bool CommandStreamMatched,
    bool PassGraphMatched,
    bool OverdrawMatched,
    bool FramebufferMatched,
    bool TextProofAttested,
    bool GeometryProofAttested,
    ulong BaselineGpuDurationNs,
    ulong ReplayGpuDurationNs,
    ulong ReplayOwnedGpuBytes,
    uint ReplayMaxOverdraw,
    uint ReplayMeanOverdrawMilli,
    string FailureSummary);

/// <summary>
/// Deterministic binary codec, overdraw accumulator, memory-budget evaluator,
/// replay verifier, and trace exporter for ProGPU's canonical <c>PGFC</c> v1 format.
/// </summary>
public static class FrameCaptureArchive
{
    public const uint Magic = 0x4346_4750u; // "PGFC"
    public const uint Version = 1u;
    public const uint EndianMarker = 0x0102_0304u;
    public const int Alignment = 8;
    public const int HeaderSize = 64;
    public const int PassRecordSize = 64;
    public const int MemoryRecordSize = 80;
    public const int TrailerSize = 64;
    public const uint MaxPasses = 4096u;
    /// <summary>
    /// Maximum passes with hardware WebGPU timestamp pairs inside a single query set
    /// (WebGPU spec §11.1 caps <c>GPUQuerySet</c> at <c>4096</c> queries = <c>2048</c> begin/end pairs).
    /// </summary>
    public const uint MaxTimestampedPasses = 2048u;
    public const uint MaxTimestampQueries = MaxTimestampedPasses * 2u;
    public const uint MaxLabelBytes = 1024u * 1024u;
    public const uint MaxCommandStreamBytes = 512u * 1024u * 1024u;
    public const uint MaxOverdrawPixels = 64u * 1024u * 1024u;
    public const uint NoParentPass = uint.MaxValue;
    public const uint NoTimestampSlot = uint.MaxValue;
    public const uint OverdrawBoxFlagDisabled = 2u;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public const ulong Fnv1aOffsetBasis = 0xcbf29ce484222325UL;
    public const ulong Fnv1aPrime = 0x00000100000001b3UL;

    /// <summary>
    /// Canonical six-tier overdraw heatmap palette matching <c>OverdrawColorFilter.wgsl</c>
    /// and <c>FrameOverdrawAccumulate.wgsl</c>: cool blue (1x), teal (2x), green (3x),
    /// amber (4x), orange-red (5x), and magenta-red (6x+).
    /// </summary>
    public static readonly Vector4[] DefaultOverdrawPalette =
    [
        new Vector4(0.16f, 0.50f, 0.96f, 0.55f),
        new Vector4(0.12f, 0.78f, 0.68f, 0.65f),
        new Vector4(0.32f, 0.85f, 0.28f, 0.75f),
        new Vector4(0.96f, 0.80f, 0.14f, 0.82f),
        new Vector4(0.96f, 0.42f, 0.12f, 0.90f),
        new Vector4(0.92f, 0.10f, 0.28f, 0.96f)
    ];

    public static ulong AlignUp8(ulong value)
    {
        if (value > ulong.MaxValue - 7UL)
        {
            throw new OverflowException("PGFC section alignment overflowed 64-bit bounds.");
        }
        return (value + 7UL) & ~7UL;
    }

    public static ulong SaturatingAdd(ulong a, ulong b) =>
        a > ulong.MaxValue - b ? ulong.MaxValue : a + b;

    /// <summary>
    /// Computes the deterministic FNV-1a 64-bit hash over <paramref name="data"/>.
    /// </summary>
    public static ulong ComputeFnv1a64(ReadOnlySpan<byte> data, ulong seed = Fnv1aOffsetBasis)
    {
        ulong hash = seed;
        for (int i = 0; i < data.Length; i++)
        {
            hash ^= data[i];
            hash *= Fnv1aPrime;
        }
        return hash;
    }

    public static ulong HashUInt32(ulong hash, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        return ComputeFnv1a64(buf, hash);
    }

    public static ulong HashUInt64(ulong hash, ulong value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buf, value);
        return ComputeFnv1a64(buf, hash);
    }

    /// <summary>
    /// Computes the deterministic topology hash of the pass graph (intentionally independent
    /// of wall-clock and GPU timestamp durations so deterministic replays match bit-for-bit).
    /// </summary>
    public static ulong ComputePassGraphHash(IReadOnlyList<FramePassRecord> passes)
    {
        ulong hash = Fnv1aOffsetBasis;
        hash = HashUInt32(hash, (uint)passes.Count);
        for (int i = 0; i < passes.Count; i++)
        {
            var p = passes[i];
            hash = HashUInt32(hash, p.PassIndex);
            hash = HashUInt32(hash, (uint)p.Kind);
            hash = HashUInt32(hash, p.ParentPassIndex);
            hash = HashUInt32(hash, p.DrawCalls);
            hash = HashUInt32(hash, p.DispatchCalls);
            hash = HashUInt32(hash, p.PrimitiveCount);
            byte[] labelBytes = StrictUtf8.GetBytes(p.Label ?? string.Empty);
            hash = HashUInt32(hash, (uint)labelBytes.Length);
            hash = ComputeFnv1a64(labelBytes, hash);
        }
        return hash;
    }

    /// <summary>
    /// Computes the deterministic FNV-1a 64-bit hash over an overdraw grid and its dimensions.
    /// </summary>
    public static ulong ComputeOverdrawHash(uint width, uint height, ReadOnlySpan<byte> grid)
    {
        ulong hash = Fnv1aOffsetBasis;
        hash = HashUInt32(hash, width);
        hash = HashUInt32(hash, height);
        return ComputeFnv1a64(grid, hash);
    }

    /// <summary>
    /// Converts a non-decreasing pair of WebGPU timestamp ticks into nanoseconds using
    /// monotone saturating floor arithmetic matching the Lean 4 formal model.
    /// </summary>
    public static ulong ComputeTimestampDurationNs(ulong beginTicks, ulong endTicks, float timestampPeriodNs)
    {
        if (endTicks <= beginTicks || !float.IsFinite(timestampPeriodNs) || timestampPeriodNs <= 0f)
        {
            return 0UL;
        }
        ulong delta = endTicks - beginTicks;
        if (timestampPeriodNs == 1.0f)
        {
            return delta;
        }
        double scaled = delta * (double)timestampPeriodNs;
        if (!double.IsFinite(scaled) || scaled <= 0.0)
        {
            return 0UL;
        }
        // 2^64 is exact in IEEE-754 double; any value >= 2^64 saturates to ulong.MaxValue.
        const double TwoPow64 = 18446744073709551616.0;
        if (scaled >= TwoPow64)
        {
            return ulong.MaxValue;
        }
        return (ulong)Math.Floor(scaled);
    }

    /// <summary>
    /// Allocates a disjoint timestamp query slot pair <c>(2 * passIndex, 2 * passIndex + 1)</c>
    /// bounded strictly below <c>2 * maxPasses &lt;= 4096</c> (WebGPU max query set size).
    /// </summary>
    public static bool TryAllocateTimestampPair(
        uint passIndex,
        uint maxPasses,
        out uint beginSlot,
        out uint endSlot)
    {
        if (passIndex >= maxPasses || maxPasses > MaxTimestampedPasses)
        {
            beginSlot = NoTimestampSlot;
            endSlot = NoTimestampSlot;
            return false;
        }
        beginSlot = passIndex * 2u;
        endSlot = beginSlot + 1u;
        return true;
    }

    /// <summary>
    /// Computes exact logical texel bytes across mip levels matching ProGPU's native
    /// memory inventory and Lean 4 formal model. Returns <c>false</c> for opaque/compressed
    /// formats or overflow.
    /// </summary>
    public static bool TryComputeLogicalTextureBytes(
        uint width,
        uint height,
        uint depthOrArrayLayers,
        uint mipLevelCount,
        uint sampleCount,
        TextureFormat format,
        TextureDimension dimension,
        out ulong totalBytes)
    {
        totalBytes = 0UL;
        uint texelBytes = format switch
        {
            TextureFormat.R8Unorm or TextureFormat.R8Snorm or TextureFormat.R8Uint or TextureFormat.R8Sint or
            TextureFormat.Stencil8 => 1u,
            TextureFormat.RG8Unorm or TextureFormat.RG8Snorm or TextureFormat.RG8Uint or TextureFormat.RG8Sint or
            TextureFormat.R16float or TextureFormat.R16Uint or TextureFormat.R16Sint or
            TextureFormat.Depth16Unorm => 2u,
            TextureFormat.Rgba8Unorm or TextureFormat.Rgba8UnormSrgb or
            TextureFormat.Rgba8Snorm or TextureFormat.Rgba8Uint or TextureFormat.Rgba8Sint or
            TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb or
            TextureFormat.Rgb10A2Unorm or TextureFormat.Rgb10A2Uint or
            TextureFormat.RG11B10Ufloat or TextureFormat.Rgb9E5Ufloat or
            TextureFormat.RG16float or TextureFormat.RG16Uint or TextureFormat.RG16Sint or
            TextureFormat.R32float or TextureFormat.R32Uint or TextureFormat.R32Sint or
            TextureFormat.Depth32float => 4u,
            TextureFormat.Rgba16float or TextureFormat.Rgba16Uint or TextureFormat.Rgba16Sint or
            TextureFormat.RG32float or TextureFormat.RG32Uint or TextureFormat.RG32Sint => 8u,
            TextureFormat.Rgba32float or TextureFormat.Rgba32Uint or TextureFormat.Rgba32Sint => 16u,
            _ => 0u
        };
        if (texelBytes == 0u || width == 0u || height == 0u || depthOrArrayLayers == 0u ||
            mipLevelCount == 0u || mipLevelCount > 32u || sampleCount == 0u)
        {
            return false;
        }

        bool isVolume = dimension == TextureDimension.Dimension3D;
        uint w = width;
        uint h = height;
        uint d = depthOrArrayLayers;
        ulong total = 0UL;
        for (uint mip = 0u; mip < mipLevelCount; mip++)
        {
            ulong bytes = w;
            if (bytes > ulong.MaxValue / h) return false;
            bytes *= h;
            if (bytes > ulong.MaxValue / d) return false;
            bytes *= d;
            if (bytes > ulong.MaxValue / sampleCount) return false;
            bytes *= sampleCount;
            if (bytes > ulong.MaxValue / texelBytes) return false;
            bytes *= texelBytes;
            if (total > ulong.MaxValue - bytes) return false;
            total += bytes;

            w = Math.Max(1u, w / 2u);
            h = Math.Max(1u, h / 2u);
            if (isVolume)
            {
                d = Math.Max(1u, d / 2u);
            }
        }

        totalBytes = total;
        return true;
    }

    /// <summary>
    /// Evaluates memory, GPU duration, and overdraw budgets into a deterministic
    /// <see cref="FrameMemoryBudgetRecord"/>.
    /// </summary>
    public static FrameMemoryBudgetRecord EvaluateMemoryBudget(
        FrameMemoryBudgetPolicy policy,
        ulong ownedBufferBytes,
        ulong ownedTextureBytes,
        ulong stagingUploadBytes,
        ulong peakGpuBytes,
        uint ownedBufferCount,
        uint ownedTextureCount,
        ulong totalGpuDurationNs,
        OverdrawHeatmapStats overdrawStats,
        float timestampPeriodNs)
    {
        if (!policy.IsValid)
        {
            throw new ArgumentException("SuspendTargetBytes cannot exceed MaxGpuBytes.", nameof(policy));
        }

        ulong totalOwned = SaturatingAdd(ownedBufferBytes, ownedTextureBytes);
        ulong effectivePeak = Math.Max(peakGpuBytes, totalOwned);
        FrameMemoryBudgetFlags flags = FrameMemoryBudgetFlags.None;
        if (policy.MaxGpuBytes > 0 && totalOwned > policy.MaxGpuBytes)
        {
            flags |= FrameMemoryBudgetFlags.GpuBudgetExceeded;
        }
        if (policy.MaxStagingBytes > 0 && stagingUploadBytes > policy.MaxStagingBytes)
        {
            flags |= FrameMemoryBudgetFlags.StagingBudgetExceeded;
        }
        if (policy.MaxFrameGpuDurationNs > 0 && totalGpuDurationNs > policy.MaxFrameGpuDurationNs)
        {
            flags |= FrameMemoryBudgetFlags.PassTimeBudgetExceeded;
        }
        if ((policy.MaxOverdrawDepth > 0 && overdrawStats.MaxOverdraw > policy.MaxOverdrawDepth) ||
            (policy.MaxMeanOverdrawMilli > 0 && overdrawStats.MeanOverdrawMilli > policy.MaxMeanOverdrawMilli))
        {
            flags |= FrameMemoryBudgetFlags.OverdrawBudgetExceeded;
        }

        uint utilizationBps = 0u;
        if (policy.MaxGpuBytes > 0)
        {
            UInt128 scaled = ((UInt128)totalOwned * 10000u) / policy.MaxGpuBytes;
            utilizationBps = scaled > uint.MaxValue ? uint.MaxValue : (uint)scaled;
        }

        return new FrameMemoryBudgetRecord(
            policy.MaxGpuBytes,
            policy.MaxStagingBytes,
            policy.SuspendTargetBytes,
            ownedBufferBytes,
            ownedTextureBytes,
            stagingUploadBytes,
            effectivePeak,
            ownedBufferCount,
            ownedTextureCount,
            flags,
            utilizationBps,
            timestampPeriodNs);
    }

    /// <summary>
    /// Deterministic CPU reference matching <c>FrameOverdrawAccumulate.wgsl</c> pixel-for-pixel.
    /// Produces a row-major saturated <c>byte[width * height]</c> overdraw depth grid.
    /// </summary>
    public static byte[] RasterizeOverdrawGrid(
        uint width,
        uint height,
        ReadOnlySpan<FrameOverdrawBoxRecord> boxes)
    {
        if (width == 0u || height == 0u)
        {
            return Array.Empty<byte>();
        }
        ulong pixelCount = (ulong)width * height;
        if (pixelCount > MaxOverdrawPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Overdraw grid exceeds PGFC maximum pixel budget.");
        }

        byte[] grid = new byte[pixelCount];
        for (int i = 0; i < boxes.Length; i++)
        {
            var box = boxes[i];
            if ((box.Flags & OverdrawBoxFlagDisabled) != 0u ||
                box.Weight == 0u || box.MinX >= box.MaxX || box.MinY >= box.MaxY)
            {
                continue;
            }
            uint x0 = Math.Min(box.MinX, width);
            uint x1 = Math.Min(box.MaxX, width);
            uint y0 = Math.Min(box.MinY, height);
            uint y1 = Math.Min(box.MaxY, height);
            if (x0 >= x1 || y0 >= y1)
            {
                continue;
            }

            uint w = Math.Min(box.Weight, 255u);
            for (uint y = y0; y < y1; y++)
            {
                int rowOffset = checked((int)(y * width));
                for (uint x = x0; x < x1; x++)
                {
                    uint next = (uint)grid[rowOffset + (int)x] + w;
                    grid[rowOffset + (int)x] = next >= 255u ? (byte)255 : (byte)next;
                }
            }
        }
        return grid;
    }

    /// <summary>
    /// Maps an overdraw count into the six-tier palette index <c>[0, 5]</c> (or <c>-1</c> for zero),
    /// matching <c>OverdrawColorFilter.wgsl</c> and <c>ProGpuLean.Src.ProGPUCompute.ShadersPart02.overdrawBucket</c>.
    /// </summary>
    public static int ClassifyOverdrawBucket(byte count) =>
        count == 0 ? -1 : Math.Min(count - 1, 5);

    /// <summary>
    /// Summarizes a row-major overdraw grid into exact histogram buckets and milli-precision mean overdraw.
    /// </summary>
    public static OverdrawHeatmapStats SummarizeOverdrawGrid(uint width, uint height, ReadOnlySpan<byte> grid)
    {
        if (width == 0u || height == 0u || grid.Length == 0)
        {
            return new OverdrawHeatmapStats(width, height, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        uint covered = 0;
        ulong total = 0;
        uint maxDepth = 0;
        uint b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
        int expected = checked((int)Math.Min((ulong)width * height, (ulong)grid.Length));
        for (int i = 0; i < expected; i++)
        {
            byte c = grid[i];
            switch (c)
            {
                case 0: if (b0 < uint.MaxValue) b0++; break;
                case 1: if (b1 < uint.MaxValue) b1++; break;
                case 2: if (b2 < uint.MaxValue) b2++; break;
                case 3: if (b3 < uint.MaxValue) b3++; break;
                case 4: if (b4 < uint.MaxValue) b4++; break;
                case 5: if (b5 < uint.MaxValue) b5++; break;
                default: if (b6 < uint.MaxValue) b6++; break;
            }
            if (c > 0)
            {
                if (covered < uint.MaxValue) covered++;
                total = SaturatingAdd(total, c);
                if (c > maxDepth) maxDepth = c;
            }
        }

        uint meanMilli = covered == 0 ? 0u : (uint)Math.Min((total * 1000UL) / covered, uint.MaxValue);
        return new OverdrawHeatmapStats(width, height, covered, total, maxDepth, meanMilli, b0, b1, b2, b3, b4, b5, b6);
    }

    private static float SanitizeUnitChannel(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;

    private static byte QuantizeUnitChannel(float value) =>
        (byte)Math.Floor(SanitizeUnitChannel(value) * 255.0 + 0.5);

    /// <summary>
    /// Colorizes an accumulated overdraw grid into premultiplied RGBA8 pixels matching
    /// <c>OverdrawColorFilter.wgsl</c> and <c>FrameOverdrawAccumulate.wgsl</c>.
    /// </summary>
    public static byte[] ColorizeOverdrawGridRgba8(
        uint width,
        uint height,
        ReadOnlySpan<byte> grid,
        ReadOnlySpan<Vector4> palette = default)
    {
        if (width == 0u || height == 0u)
        {
            return Array.Empty<byte>();
        }
        ulong pixelCount64 = (ulong)width * height;
        if (pixelCount64 > MaxOverdrawPixels || pixelCount64 > (ulong)(int.MaxValue / 4))
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Overdraw grid exceeds PGFC maximum pixel budget.");
        }

        var colors = palette.Length == 6 ? palette : DefaultOverdrawPalette.AsSpan();
        int pixelCount = (int)pixelCount64;
        byte[] rgba = new byte[pixelCount * 4];
        int count = Math.Min(pixelCount, grid.Length);
        for (int i = 0; i < count; i++)
        {
            int bucket = ClassifyOverdrawBucket(grid[i]);
            if (bucket < 0)
            {
                continue;
            }
            Vector4 c = colors[bucket];
            float a = SanitizeUnitChannel(c.W);
            float r = SanitizeUnitChannel(c.X);
            float g = SanitizeUnitChannel(c.Y);
            float b = SanitizeUnitChannel(c.Z);
            rgba[i * 4 + 0] = QuantizeUnitChannel(r * a);
            rgba[i * 4 + 1] = QuantizeUnitChannel(g * a);
            rgba[i * 4 + 2] = QuantizeUnitChannel(b * a);
            rgba[i * 4 + 3] = QuantizeUnitChannel(a);
        }
        return rgba;
    }

    private static bool IsAllZero(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Computes canonical section hashes and the exact <c>PGFC</c> v1 <c>ArchiveChecksum</c>
    /// for an in-memory <see cref="FrameGraphCapture"/> without a redundant decode round-trip.
    /// </summary>
    public static FrameGraphCapture FinalizeCapture(FrameGraphCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ulong streamHash = ComputeFnv1a64(capture.CommandStream);
        ulong graphHash = ComputePassGraphHash(capture.Passes);
        ulong overdrawHash = ComputeOverdrawHash(capture.OverdrawWidth, capture.OverdrawHeight, capture.OverdrawGrid);
        byte[] encoded = Encode(capture);
        ulong archiveChecksum = BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(encoded.Length - 8, 8));
        var finalizedTrailer = capture.Trailer with
        {
            CommandStreamHash = streamHash,
            PassGraphHash = graphHash,
            OverdrawHash = overdrawHash,
            ArchiveChecksum = archiveChecksum
        };
        return new FrameGraphCapture(
            capture.FrameIndex,
            capture.ViewportWidth,
            capture.ViewportHeight,
            capture.DpiScale,
            capture.TargetFormat,
            capture.Flags,
            capture.Passes,
            capture.MemoryBudget,
            capture.CommandStream,
            capture.OverdrawWidth,
            capture.OverdrawHeight,
            capture.OverdrawGrid,
            finalizedTrailer);
    }

    /// <summary>
    /// Serializes a <see cref="FrameGraphCapture"/> into the canonical 8-byte aligned
    /// little-endian <c>PGFC</c> v1 binary format (byte-identical to Rust and C++).
    /// </summary>
    public static byte[] Encode(FrameGraphCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        if (!float.IsFinite(capture.DpiScale) || capture.DpiScale <= 0f)
        {
            throw new ArgumentException("PGFC DpiScale must be finite and positive.", nameof(capture));
        }
        if (!float.IsFinite(capture.MemoryBudget.TimestampPeriodNs) || capture.MemoryBudget.TimestampPeriodNs <= 0f)
        {
            throw new ArgumentException("PGFC TimestampPeriodNs must be finite and positive.", nameof(capture));
        }
        if (capture.Passes.Count > MaxPasses)
        {
            throw new InvalidOperationException($"PGFC supports at most {MaxPasses} passes.");
        }
        if (capture.CommandStream.Length > MaxCommandStreamBytes)
        {
            throw new InvalidOperationException("Command stream exceeds PGFC maximum size.");
        }
        if ((capture.OverdrawWidth == 0u) != (capture.OverdrawHeight == 0u))
        {
            throw new ArgumentException("Overdraw dimensions must either both be zero or both be non-zero.", nameof(capture));
        }
        ulong expectedOverdrawBytes = (ulong)capture.OverdrawWidth * capture.OverdrawHeight;
        if (expectedOverdrawBytes > MaxOverdrawPixels)
        {
            throw new InvalidOperationException("Overdraw dimensions exceed PGFC maximum size.");
        }
        if ((ulong)capture.OverdrawGrid.Length != expectedOverdrawBytes)
        {
            throw new ArgumentException("OverdrawGrid length must equal OverdrawWidth * OverdrawHeight.");
        }

        // Build UTF-8 length-prefixed label table and validate pass topology.
        using var labelStream = new MemoryStream();
        for (int i = 0; i < capture.Passes.Count; i++)
        {
            var p = capture.Passes[i];
            uint kindVal = (uint)p.Kind;
            if (kindVal < (uint)FramePassKind.Render || kindVal > (uint)FramePassKind.Present)
            {
                throw new ArgumentException($"Invalid PGFC pass kind: {kindVal}.", nameof(capture));
            }
            if (p.PassIndex != (uint)i)
            {
                throw new ArgumentException($"PGFC pass index mismatch at position {i}: got {p.PassIndex}.", nameof(capture));
            }
            if (p.ParentPassIndex != NoParentPass && p.ParentPassIndex >= p.PassIndex)
            {
                throw new ArgumentException($"PGFC pass parent index {p.ParentPassIndex} must be < pass index {p.PassIndex} or NoParentPass.", nameof(capture));
            }
            byte[] utf8 = StrictUtf8.GetBytes(p.Label ?? string.Empty);
            if (utf8.Length > ushort.MaxValue)
            {
                throw new InvalidOperationException("Pass label exceeds 65535 UTF-8 bytes.");
            }
            Span<byte> lenBuf = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(lenBuf, (ushort)utf8.Length);
            labelStream.Write(lenBuf);
            labelStream.Write(utf8);
        }
        byte[] labelTable = labelStream.ToArray();
        if ((uint)labelTable.Length > MaxLabelBytes)
        {
            throw new InvalidOperationException("Pass label table exceeds PGFC maximum size.");
        }

        ulong passesBytes = (ulong)capture.Passes.Count * PassRecordSize;
        ulong labelsAligned = AlignUp8((ulong)labelTable.Length);
        ulong streamAligned = AlignUp8((ulong)capture.CommandStream.Length);
        ulong overdrawAligned = AlignUp8((ulong)capture.OverdrawGrid.Length);
        ulong totalBytes = HeaderSize + passesBytes + MemoryRecordSize +
            labelsAligned + streamAligned + overdrawAligned + TrailerSize;
        if (totalBytes > int.MaxValue)
        {
            throw new InvalidOperationException("PGFC archive exceeds addressable array capacity.");
        }

        byte[] output = new byte[(int)totalBytes];
        Span<byte> span = output;

        // 1. Header (64 bytes)
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..12], EndianMarker);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..16], (uint)capture.Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(span[16..24], capture.FrameIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..28], capture.ViewportWidth);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..32], capture.ViewportHeight);
        BinaryPrimitives.WriteUInt32LittleEndian(span[32..36], BitConverter.SingleToUInt32Bits(capture.DpiScale));
        BinaryPrimitives.WriteUInt32LittleEndian(span[36..40], capture.TargetFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..44], (uint)capture.Passes.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span[44..48], (uint)labelTable.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[48..52], (uint)capture.CommandStream.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[52..56], capture.OverdrawWidth);
        BinaryPrimitives.WriteUInt32LittleEndian(span[56..60], capture.OverdrawHeight);
        BinaryPrimitives.WriteUInt32LittleEndian(span[60..64], (uint)totalBytes);

        int offset = HeaderSize;

        // 2. Pass records (64 bytes each)
        for (int i = 0; i < capture.Passes.Count; i++)
        {
            var p = capture.Passes[i];
            Span<byte> rec = span.Slice(offset, PassRecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0..4], p.PassIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[4..8], (uint)p.Kind);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[8..12], p.ParentPassIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[12..16], p.DrawCalls);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[16..20], p.DispatchCalls);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[20..24], p.PrimitiveCount);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[24..28], p.BeginTimestampSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[28..32], p.EndTimestampSlot);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[32..40], p.GpuBeginTicks);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[40..48], p.GpuEndTicks);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[48..56], p.GpuDurationNs);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[56..64], p.CpuEncodeNs);
            offset += PassRecordSize;
        }

        // 3. Memory budget record (80 bytes)
        var mem = capture.MemoryBudget;
        Span<byte> memSpan = span.Slice(offset, MemoryRecordSize);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[0..8], mem.MaxGpuBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[8..16], mem.MaxStagingBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[16..24], mem.SuspendTargetBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[24..32], mem.OwnedBufferBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[32..40], mem.OwnedTextureBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[40..48], mem.StagingUploadBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(memSpan[48..56], mem.PeakGpuBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[56..60], mem.OwnedBufferCount);
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[60..64], mem.OwnedTextureCount);
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[64..68], (uint)mem.BudgetFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[68..72], mem.UtilizationBps);
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[72..76], BitConverter.SingleToUInt32Bits(mem.TimestampPeriodNs));
        BinaryPrimitives.WriteUInt32LittleEndian(memSpan[76..80], 0u);
        offset += MemoryRecordSize;

        // 4. Pass labels (padded to 8-byte boundary)
        labelTable.CopyTo(span.Slice(offset, labelTable.Length));
        offset += (int)labelsAligned;

        // 5. Batched command stream (padded to 8-byte boundary)
        capture.CommandStream.CopyTo(span.Slice(offset, capture.CommandStream.Length));
        offset += (int)streamAligned;

        // 6. Overdraw grid (padded to 8-byte boundary)
        capture.OverdrawGrid.CopyTo(span.Slice(offset, capture.OverdrawGrid.Length));
        offset += (int)overdrawAligned;

        // 7. Determinism & Formal Attestation Trailer (64 bytes)
        ulong commandStreamHash = ComputeFnv1a64(capture.CommandStream);
        ulong passGraphHash = ComputePassGraphHash(capture.Passes);
        ulong overdrawHash = ComputeOverdrawHash(capture.OverdrawWidth, capture.OverdrawHeight, capture.OverdrawGrid);

        Span<byte> tr = span.Slice(offset, TrailerSize);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[0..8], commandStreamHash);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[8..16], passGraphHash);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[16..24], overdrawHash);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[24..32], capture.Trailer.FramebufferHash);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[32..40], capture.Trailer.TextProofDigest);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[40..48], capture.Trailer.GeometryProofDigest);
        BinaryPrimitives.WriteUInt32LittleEndian(tr[48..52], (uint)capture.Trailer.GateFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(tr[52..56], 0u);

        ulong checksum = ComputeFnv1a64(span[..^8]);
        BinaryPrimitives.WriteUInt64LittleEndian(tr[56..64], checksum);
        return output;
    }

    /// <summary>
    /// Decodes and strictly validates a canonical <c>PGFC</c> v1 binary capture archive.
    /// Rejects truncation, magic/version/endian mismatch, out-of-bounds lengths, non-zero padding,
    /// invalid UTF-8, invalid floats/DAG indices, hash drift, or corrupted checksums.
    /// </summary>
    public static FrameGraphCapture Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize + MemoryRecordSize + TrailerSize)
        {
            throw new InvalidDataException("PGFC archive is truncated before minimum header+memory+trailer size.");
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        if (magic != Magic)
        {
            throw new InvalidDataException($"Invalid PGFC magic: 0x{magic:X8}.");
        }
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        if (version != Version)
        {
            throw new InvalidDataException($"Unsupported PGFC version: {version}.");
        }
        uint endian = BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]);
        if (endian != EndianMarker)
        {
            throw new InvalidDataException($"Invalid PGFC endian marker: 0x{endian:X8}.");
        }

        var flags = (FrameCaptureFlags)BinaryPrimitives.ReadUInt32LittleEndian(data[12..16]);
        ulong frameIndex = BinaryPrimitives.ReadUInt64LittleEndian(data[16..24]);
        uint viewportWidth = BinaryPrimitives.ReadUInt32LittleEndian(data[24..28]);
        uint viewportHeight = BinaryPrimitives.ReadUInt32LittleEndian(data[28..32]);
        float dpiScale = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(data[32..36]));
        if (!float.IsFinite(dpiScale) || dpiScale <= 0f)
        {
            throw new InvalidDataException("PGFC header DpiScale must be finite and positive.");
        }
        uint targetFormat = BinaryPrimitives.ReadUInt32LittleEndian(data[36..40]);
        uint passCount = BinaryPrimitives.ReadUInt32LittleEndian(data[40..44]);
        uint labelTableBytes = BinaryPrimitives.ReadUInt32LittleEndian(data[44..48]);
        uint commandStreamBytes = BinaryPrimitives.ReadUInt32LittleEndian(data[48..52]);
        uint overdrawWidth = BinaryPrimitives.ReadUInt32LittleEndian(data[52..56]);
        uint overdrawHeight = BinaryPrimitives.ReadUInt32LittleEndian(data[56..60]);
        uint declaredTotalBytes = BinaryPrimitives.ReadUInt32LittleEndian(data[60..64]);

        if (passCount > MaxPasses || labelTableBytes > MaxLabelBytes || commandStreamBytes > MaxCommandStreamBytes)
        {
            throw new InvalidDataException("PGFC header counts exceed admitted limits.");
        }
        if ((overdrawWidth == 0u) != (overdrawHeight == 0u))
        {
            throw new InvalidDataException("PGFC overdraw dimensions must either both be zero or both be non-zero.");
        }
        ulong overdrawBytes = (ulong)overdrawWidth * overdrawHeight;
        if (overdrawBytes > MaxOverdrawPixels)
        {
            throw new InvalidDataException("PGFC overdraw grid exceeds admitted limits.");
        }

        ulong labelsAligned = AlignUp8(labelTableBytes);
        ulong streamAligned = AlignUp8(commandStreamBytes);
        ulong overdrawAligned = AlignUp8(overdrawBytes);
        ulong expectedTotal = HeaderSize + (ulong)passCount * PassRecordSize + MemoryRecordSize +
            labelsAligned + streamAligned + overdrawAligned + TrailerSize;
        if (declaredTotalBytes != expectedTotal || (ulong)data.Length != expectedTotal)
        {
            throw new InvalidDataException(
                $"PGFC archive length mismatch: declared={declaredTotalBytes}, expected={expectedTotal}, actual={data.Length}.");
        }

        // Verify whole-archive checksum before materializing tables.
        ulong storedChecksum = BinaryPrimitives.ReadUInt64LittleEndian(data[^8..]);
        ulong computedChecksum = ComputeFnv1a64(data[..^8]);
        if (storedChecksum != computedChecksum)
        {
            throw new InvalidDataException(
                $"PGFC checksum mismatch: stored=0x{storedChecksum:X16}, computed=0x{computedChecksum:X16}.");
        }

        int passSectionStart = HeaderSize;
        int memSectionStart = checked(passSectionStart + (int)passCount * PassRecordSize);
        int labelSectionStart = checked(memSectionStart + MemoryRecordSize);
        int streamSectionStart = checked(labelSectionStart + (int)labelsAligned);
        int overdrawSectionStart = checked(streamSectionStart + (int)streamAligned);
        int trailerStart = checked(overdrawSectionStart + (int)overdrawAligned);

        // Enforce strict zero alignment padding and zero reserved fields for canonical uniqueness.
        if (!IsAllZero(data.Slice(labelSectionStart + (int)labelTableBytes, (int)(labelsAligned - labelTableBytes))) ||
            !IsAllZero(data.Slice(streamSectionStart + (int)commandStreamBytes, (int)(streamAligned - commandStreamBytes))) ||
            !IsAllZero(data.Slice(overdrawSectionStart + (int)overdrawBytes, (int)(overdrawAligned - overdrawBytes))))
        {
            throw new InvalidDataException("PGFC alignment padding bytes must be zero.");
        }

        ReadOnlySpan<byte> memSpan = data.Slice(memSectionStart, MemoryRecordSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(memSpan[76..80]) != 0u)
        {
            throw new InvalidDataException("PGFC memory record reserved field must be zero.");
        }
        float timestampPeriodNs = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(memSpan[72..76]));
        if (!float.IsFinite(timestampPeriodNs) || timestampPeriodNs <= 0f)
        {
            throw new InvalidDataException("PGFC TimestampPeriodNs must be finite and positive.");
        }

        ReadOnlySpan<byte> tr = data.Slice(trailerStart, TrailerSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(tr[52..56]) != 0u)
        {
            throw new InvalidDataException("PGFC trailer reserved field must be zero.");
        }

        var trailer = new FrameDeterminismTrailer(
            CommandStreamHash: BinaryPrimitives.ReadUInt64LittleEndian(tr[0..8]),
            PassGraphHash: BinaryPrimitives.ReadUInt64LittleEndian(tr[8..16]),
            OverdrawHash: BinaryPrimitives.ReadUInt64LittleEndian(tr[16..24]),
            FramebufferHash: BinaryPrimitives.ReadUInt64LittleEndian(tr[24..32]),
            TextProofDigest: BinaryPrimitives.ReadUInt64LittleEndian(tr[32..40]),
            GeometryProofDigest: BinaryPrimitives.ReadUInt64LittleEndian(tr[40..48]),
            GateFlags: (FrameReplayGateFlags)BinaryPrimitives.ReadUInt32LittleEndian(tr[48..52]),
            ArchiveChecksum: storedChecksum);

        // Verify raw stream and overdraw slice hashes BEFORE allocating payload copies.
        ReadOnlySpan<byte> streamSlice = data.Slice(streamSectionStart, (int)commandStreamBytes);
        ReadOnlySpan<byte> overdrawSlice = data.Slice(overdrawSectionStart, (int)overdrawBytes);
        if (ComputeFnv1a64(streamSlice) != trailer.CommandStreamHash)
        {
            throw new InvalidDataException("PGFC command stream hash mismatch.");
        }
        if (ComputeOverdrawHash(overdrawWidth, overdrawHeight, overdrawSlice) != trailer.OverdrawHash)
        {
            throw new InvalidDataException("PGFC overdraw grid hash mismatch.");
        }

        // Decode pass labels with strict UTF-8 validation matching Rust and C++.
        string[] labels = new string[passCount];
        int labelCursor = 0;
        ReadOnlySpan<byte> labelSpan = data.Slice(labelSectionStart, (int)labelTableBytes);
        for (int i = 0; i < passCount; i++)
        {
            if (labelCursor + 2 > labelSpan.Length)
            {
                throw new InvalidDataException("PGFC label table truncated at length prefix.");
            }
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(labelSpan.Slice(labelCursor, 2));
            labelCursor += 2;
            if (labelCursor + len > labelSpan.Length)
            {
                throw new InvalidDataException("PGFC label table truncated inside UTF-8 payload.");
            }
            try
            {
                labels[i] = StrictUtf8.GetString(labelSpan.Slice(labelCursor, len));
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("PGFC pass label contains invalid UTF-8 bytes.", ex);
            }
            labelCursor += len;
        }
        if (labelCursor != labelSpan.Length)
        {
            throw new InvalidDataException("PGFC label table has trailing unparsed bytes.");
        }

        var passes = new FramePassRecord[passCount];
        for (int i = 0; i < passCount; i++)
        {
            ReadOnlySpan<byte> rec = data.Slice(passSectionStart + i * PassRecordSize, PassRecordSize);
            uint passIndex = BinaryPrimitives.ReadUInt32LittleEndian(rec[0..4]);
            if (passIndex != (uint)i)
            {
                throw new InvalidDataException($"PGFC pass index mismatch at position {i}: got {passIndex}.");
            }
            uint kindVal = BinaryPrimitives.ReadUInt32LittleEndian(rec[4..8]);
            if (kindVal < (uint)FramePassKind.Render || kindVal > (uint)FramePassKind.Present)
            {
                throw new InvalidDataException($"Unknown PGFC pass kind: {kindVal}.");
            }
            uint parentPassIndex = BinaryPrimitives.ReadUInt32LittleEndian(rec[8..12]);
            if (parentPassIndex != NoParentPass && parentPassIndex >= passIndex)
            {
                throw new InvalidDataException($"Invalid PGFC parent pass index {parentPassIndex} for pass {passIndex}.");
            }
            passes[i] = new FramePassRecord(
                PassIndex: passIndex,
                Kind: (FramePassKind)kindVal,
                ParentPassIndex: parentPassIndex,
                DrawCalls: BinaryPrimitives.ReadUInt32LittleEndian(rec[12..16]),
                DispatchCalls: BinaryPrimitives.ReadUInt32LittleEndian(rec[16..20]),
                PrimitiveCount: BinaryPrimitives.ReadUInt32LittleEndian(rec[20..24]),
                BeginTimestampSlot: BinaryPrimitives.ReadUInt32LittleEndian(rec[24..28]),
                EndTimestampSlot: BinaryPrimitives.ReadUInt32LittleEndian(rec[28..32]),
                GpuBeginTicks: BinaryPrimitives.ReadUInt64LittleEndian(rec[32..40]),
                GpuEndTicks: BinaryPrimitives.ReadUInt64LittleEndian(rec[40..48]),
                GpuDurationNs: BinaryPrimitives.ReadUInt64LittleEndian(rec[48..56]),
                CpuEncodeNs: BinaryPrimitives.ReadUInt64LittleEndian(rec[56..64]),
                Label: labels[i]);
        }

        if (ComputePassGraphHash(passes) != trailer.PassGraphHash)
        {
            throw new InvalidDataException("PGFC pass graph hash mismatch.");
        }

        var memory = new FrameMemoryBudgetRecord(
            MaxGpuBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[0..8]),
            MaxStagingBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[8..16]),
            SuspendTargetBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[16..24]),
            OwnedBufferBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[24..32]),
            OwnedTextureBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[32..40]),
            StagingUploadBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[40..48]),
            PeakGpuBytes: BinaryPrimitives.ReadUInt64LittleEndian(memSpan[48..56]),
            OwnedBufferCount: BinaryPrimitives.ReadUInt32LittleEndian(memSpan[56..60]),
            OwnedTextureCount: BinaryPrimitives.ReadUInt32LittleEndian(memSpan[60..64]),
            BudgetFlags: (FrameMemoryBudgetFlags)BinaryPrimitives.ReadUInt32LittleEndian(memSpan[64..68]),
            UtilizationBps: BinaryPrimitives.ReadUInt32LittleEndian(memSpan[68..72]),
            TimestampPeriodNs: timestampPeriodNs);

        byte[] commandStream = streamSlice.ToArray();
        byte[] overdrawGrid = overdrawSlice.ToArray();

        return new FrameGraphCapture(
            frameIndex,
            viewportWidth,
            viewportHeight,
            dpiScale,
            targetFormat,
            flags,
            passes,
            memory,
            commandStream,
            overdrawWidth,
            overdrawHeight,
            overdrawGrid,
            trailer);
    }

    /// <summary>
    /// Compares a deterministic replay capture against a golden baseline, recomputing payload hashes
    /// from the live command stream, pass graph, and overdraw grid, enforcing viewport/DPI/format parity,
    /// fail-closed framebuffer verification, memory/latency/overdraw budgets, and Lean 4 proof digests.
    /// </summary>
    public static FrameReplayVerificationReport VerifyDeterministicReplay(
        FrameGraphCapture baseline,
        FrameGraphCapture replay,
        FrameMemoryBudgetPolicy budgetPolicy = default,
        bool requireFormalAttestation = false)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(replay);

        // Always recompute canonical payload hashes directly from payload buffers so unfinalized
        // or mutated in-memory trailers can never falsely match.
        ulong baseStreamHash = ComputeFnv1a64(baseline.CommandStream);
        ulong repStreamHash = ComputeFnv1a64(replay.CommandStream);
        ulong baseGraphHash = ComputePassGraphHash(baseline.Passes);
        ulong repGraphHash = ComputePassGraphHash(replay.Passes);
        ulong baseOverdrawHash = ComputeOverdrawHash(baseline.OverdrawWidth, baseline.OverdrawHeight, baseline.OverdrawGrid);
        ulong repOverdrawHash = ComputeOverdrawHash(replay.OverdrawWidth, replay.OverdrawHeight, replay.OverdrawGrid);

        bool metadataEq =
            baseline.ViewportWidth == replay.ViewportWidth &&
            baseline.ViewportHeight == replay.ViewportHeight &&
            baseline.TargetFormat == replay.TargetFormat &&
            BitConverter.SingleToUInt32Bits(baseline.DpiScale) == BitConverter.SingleToUInt32Bits(replay.DpiScale);

        bool streamEq = baseStreamHash == repStreamHash &&
            (baseline.Trailer.CommandStreamHash == 0 || baseline.Trailer.CommandStreamHash == baseStreamHash) &&
            (replay.Trailer.CommandStreamHash == 0 || replay.Trailer.CommandStreamHash == repStreamHash);
        bool graphEq = metadataEq && baseGraphHash == repGraphHash &&
            (baseline.Trailer.PassGraphHash == 0 || baseline.Trailer.PassGraphHash == baseGraphHash) &&
            (replay.Trailer.PassGraphHash == 0 || replay.Trailer.PassGraphHash == repGraphHash);
        bool overdrawEq = baseOverdrawHash == repOverdrawHash &&
            (baseline.Trailer.OverdrawHash == 0 || baseline.Trailer.OverdrawHash == baseOverdrawHash) &&
            (replay.Trailer.OverdrawHash == 0 || replay.Trailer.OverdrawHash == repOverdrawHash);

        // Fail-closed: if the golden baseline carries a non-zero framebuffer hash, the replay MUST match it
        // (a dropped/zero replay framebuffer hash fails closed).
        bool fbEq = baseline.Trailer.FramebufferHash == 0 ||
            baseline.Trailer.FramebufferHash == replay.Trailer.FramebufferHash;

        var replayStats = replay.ComputeOverdrawStats();
        bool policyValid = budgetPolicy.IsValid;
        FrameMemoryBudgetRecord evaluatedMem;
        if (policyValid)
        {
            evaluatedMem = EvaluateMemoryBudget(
                budgetPolicy,
                replay.MemoryBudget.OwnedBufferBytes,
                replay.MemoryBudget.OwnedTextureBytes,
                replay.MemoryBudget.StagingUploadBytes,
                replay.MemoryBudget.PeakGpuBytes,
                replay.MemoryBudget.OwnedBufferCount,
                replay.MemoryBudget.OwnedTextureCount,
                replay.TotalGpuDurationNs,
                replayStats,
                replay.MemoryBudget.TimestampPeriodNs);
        }
        else
        {
            evaluatedMem = new FrameMemoryBudgetRecord(
                budgetPolicy.MaxGpuBytes,
                budgetPolicy.MaxStagingBytes,
                budgetPolicy.SuspendTargetBytes,
                replay.MemoryBudget.OwnedBufferBytes,
                replay.MemoryBudget.OwnedTextureBytes,
                replay.MemoryBudget.StagingUploadBytes,
                Math.Max(replay.MemoryBudget.PeakGpuBytes, replay.MemoryBudget.TotalOwnedGpuBytes),
                replay.MemoryBudget.OwnedBufferCount,
                replay.MemoryBudget.OwnedTextureCount,
                FrameMemoryBudgetFlags.GpuBudgetExceeded,
                0u,
                replay.MemoryBudget.TimestampPeriodNs);
        }

        bool memOk = policyValid && evaluatedMem.BudgetFlags == FrameMemoryBudgetFlags.None;
        bool textOk = replay.Trailer.TextProofDigest != 0 &&
            (baseline.Trailer.TextProofDigest == 0 || baseline.Trailer.TextProofDigest == replay.Trailer.TextProofDigest);
        bool geomOk = replay.Trailer.GeometryProofDigest != 0 &&
            (baseline.Trailer.GeometryProofDigest == 0 || baseline.Trailer.GeometryProofDigest == replay.Trailer.GeometryProofDigest);

        FrameReplayGateFlags gateFlags = FrameReplayGateFlags.None;
        if (streamEq) gateFlags |= FrameReplayGateFlags.CommandStreamMatched;
        if (graphEq) gateFlags |= FrameReplayGateFlags.PassGraphMatched;
        if (overdrawEq) gateFlags |= FrameReplayGateFlags.OverdrawMatched;
        if (memOk) gateFlags |= FrameReplayGateFlags.MemoryBudgetPassed;
        if (textOk) gateFlags |= FrameReplayGateFlags.TextProofAttested;
        if (geomOk) gateFlags |= FrameReplayGateFlags.GeometryProofAttested;
        if (fbEq) gateFlags |= FrameReplayGateFlags.FramebufferMatched;

        var failures = new List<string>();
        if (!metadataEq) failures.Add("viewport_or_format_mismatch");
        if (!streamEq) failures.Add("command_stream_hash_mismatch");
        if (!graphEq) failures.Add("pass_graph_hash_mismatch");
        if (!overdrawEq) failures.Add("overdraw_hash_mismatch");
        if (!fbEq) failures.Add("framebuffer_hash_mismatch");
        if (!policyValid) failures.Add("invalid_budget_policy");
        else if (!memOk) failures.Add($"budget_violation:{evaluatedMem.BudgetFlags}");
        if (requireFormalAttestation && !textOk) failures.Add("missing_or_drifted_text_proof_digest");
        if (requireFormalAttestation && !geomOk) failures.Add("missing_or_drifted_geometry_proof_digest");

        bool passed = failures.Count == 0;
        return new FrameReplayVerificationReport(
            Passed: passed,
            GateFlags: gateFlags,
            BudgetViolations: evaluatedMem.BudgetFlags,
            CommandStreamMatched: streamEq,
            PassGraphMatched: graphEq,
            OverdrawMatched: overdrawEq,
            FramebufferMatched: fbEq,
            TextProofAttested: textOk,
            GeometryProofAttested: geomOk,
            BaselineGpuDurationNs: baseline.TotalGpuDurationNs,
            ReplayGpuDurationNs: replay.TotalGpuDurationNs,
            ReplayOwnedGpuBytes: evaluatedMem.TotalOwnedGpuBytes,
            ReplayMaxOverdraw: replayStats.MaxOverdraw,
            ReplayMeanOverdrawMilli: replayStats.MeanOverdrawMilli,
            FailureSummary: passed ? string.Empty : string.Join(", ", failures));
    }

    private static ulong NsToRoundedMicros(ulong ns)
    {
        ulong q = ns / 1000UL;
        ulong r = ns % 1000UL;
        return r >= 500UL ? SaturatingAdd(q, 1UL) : q;
    }

    /// <summary>
    /// Exports a valid RFC 8259 Chrome Trace Event (<c>chrome://tracing</c> / Perfetto) JSON document
    /// visualizing every captured GPU pass, CPU encode span, memory counters, and overdraw stats.
    /// </summary>
    public static string ExportChromeTraceJson(FrameGraphCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var stats = capture.ComputeOverdrawStats();
        var sb = new StringBuilder(1024);
        sb.Append("{\"traceEvents\":[");

        bool useHwTicks = (capture.Flags & FrameCaptureFlags.HasTimestampQueries) != 0 &&
            float.IsFinite(capture.MemoryBudget.TimestampPeriodNs) &&
            capture.MemoryBudget.TimestampPeriodNs > 0f;
        ulong minBeginTick = ulong.MaxValue;
        if (useHwTicks)
        {
            for (int i = 0; i < capture.Passes.Count; i++)
            {
                var p = capture.Passes[i];
                if (p.GpuEndTicks > p.GpuBeginTicks && p.GpuBeginTicks < minBeginTick)
                {
                    minBeginTick = p.GpuBeginTicks;
                }
            }
            if (minBeginTick == ulong.MaxValue)
            {
                useHwTicks = false;
            }
        }

        ulong cursorUs = 0;
        bool wroteEvent = false;
        for (int i = 0; i < capture.Passes.Count; i++)
        {
            if (wroteEvent) sb.Append(',');
            wroteEvent = true;
            var p = capture.Passes[i];
            ulong rawNs = p.GpuDurationNs > 0 ? p.GpuDurationNs : p.CpuEncodeNs;
            ulong durUs = Math.Max(1UL, NsToRoundedMicros(rawNs));
            ulong tsUs = (useHwTicks && p.GpuEndTicks > p.GpuBeginTicks && p.GpuBeginTicks >= minBeginTick)
                ? NsToRoundedMicros(ComputeTimestampDurationNs(minBeginTick, p.GpuBeginTicks, capture.MemoryBudget.TimestampPeriodNs))
                : cursorUs;

            sb.Append("{\"name\":\"");
            AppendJsonEscaped(sb, p.Label);
            sb.Append("\",\"cat\":\"");
            sb.Append(p.Kind.ToString());
            sb.Append("\",\"ph\":\"X\",\"pid\":1,\"tid\":");
            sb.Append(p.Kind == FramePassKind.Compute || p.Kind == FramePassKind.Overdraw ? 2 : 1);
            sb.Append(",\"ts\":");
            sb.Append(tsUs.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"dur\":");
            sb.Append(durUs.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"args\":{\"passIndex\":");
            sb.Append(p.PassIndex.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"parentPassIndex\":");
            sb.Append(p.ParentPassIndex.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"drawCalls\":");
            sb.Append(p.DrawCalls.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"dispatchCalls\":");
            sb.Append(p.DispatchCalls.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"primitives\":");
            sb.Append(p.PrimitiveCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"gpuDurationNs\":");
            sb.Append(p.GpuDurationNs.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"cpuEncodeNs\":");
            sb.Append(p.CpuEncodeNs.ToString(CultureInfo.InvariantCulture));
            sb.Append("}}");
            cursorUs = SaturatingAdd(cursorUs, durUs);
        }

        // Emit Chrome Trace memory counter track ("ph":"C").
        if (wroteEvent) sb.Append(',');
        sb.Append("{\"name\":\"ProGPU Memory\",\"cat\":\"Memory\",\"ph\":\"C\",\"pid\":1,\"tid\":3,\"ts\":0,\"args\":{\"ownedGpuBytes\":");
        sb.Append(capture.MemoryBudget.TotalOwnedGpuBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"stagingUploadBytes\":");
        sb.Append(capture.MemoryBudget.StagingUploadBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"peakGpuBytes\":");
        sb.Append(capture.MemoryBudget.PeakGpuBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"utilizationBps\":");
        sb.Append(capture.MemoryBudget.UtilizationBps.ToString(CultureInfo.InvariantCulture));
        sb.Append("}}");

        sb.Append("],\"progpuFrameSummary\":{\"frameIndex\":");
        sb.Append(capture.FrameIndex.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"viewport\":[");
        sb.Append(capture.ViewportWidth.ToString(CultureInfo.InvariantCulture));
        sb.Append(',');
        sb.Append(capture.ViewportHeight.ToString(CultureInfo.InvariantCulture));
        sb.Append("],\"totalGpuDurationNs\":");
        sb.Append(capture.TotalGpuDurationNs.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"ownedGpuBytes\":");
        sb.Append(capture.MemoryBudget.TotalOwnedGpuBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"stagingUploadBytes\":");
        sb.Append(capture.MemoryBudget.StagingUploadBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"peakGpuBytes\":");
        sb.Append(capture.MemoryBudget.PeakGpuBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"maxGpuBytes\":");
        sb.Append(capture.MemoryBudget.MaxGpuBytes.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"utilizationBps\":");
        sb.Append(capture.MemoryBudget.UtilizationBps.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"budgetFlags\":");
        sb.Append(((uint)capture.MemoryBudget.BudgetFlags).ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"maxOverdraw\":");
        sb.Append(stats.MaxOverdraw.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"meanOverdrawMilli\":");
        sb.Append(stats.MeanOverdrawMilli.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"commandStreamHash\":\"0x");
        sb.Append(capture.Trailer.CommandStreamHash.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\",\"passGraphHash\":\"0x");
        sb.Append(capture.Trailer.PassGraphHash.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\",\"overdrawHash\":\"0x");
        sb.Append(capture.Trailer.OverdrawHash.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\",\"framebufferHash\":\"0x");
        sb.Append(capture.Trailer.FramebufferHash.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\",\"textProofDigest\":\"0x");
        sb.Append(capture.Trailer.TextProofDigest.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\",\"geometryProofDigest\":\"0x");
        sb.Append(capture.Trailer.GeometryProofDigest.ToString("x16", CultureInfo.InvariantCulture));
        sb.Append("\"}}");
        return sb.ToString();
    }

    private static void AppendJsonEscaped(StringBuilder sb, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
    }
}
