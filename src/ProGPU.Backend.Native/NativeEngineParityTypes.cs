using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

/// <summary>
/// Optional engine creation flags matching <c>PROGPU_NATIVE_ENGINE_*</c> in <c>progpu_native.h</c>.
/// </summary>
[Flags]
public enum NativeEngineOptionsFlags : ulong
{
    None = 0UL,
    GroupsBeforeRootPass = NativeMethods.EngineGroupsBeforeRootPass,
    TrustedSceneStream = NativeMethods.EngineTrustedSceneStream,
    MemoryProfileBrowser = NativeMethods.EngineMemoryProfileBrowser,
    NoComputeRasterFallback = NativeMethods.EngineNoComputeRasterFallback
}

/// <summary>Byte range descriptor for <c>progpu_native_scene_delta</c> (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeSceneDeltaRange
{
    public NativeSceneDeltaRange(ulong offset, ulong size)
    {
        Offset = offset;
        Size = size;
    }

    public readonly ulong Offset;
    public readonly ulong Size;
}

/// <summary>Scene byte-delta descriptor matching <c>progpu_native_scene_delta</c> (56 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeSceneDelta
{
    public uint StructSize;
    public uint RangeCount;
    public ulong SceneId;
    public ulong BaseGeneration;
    public ulong StreamSize;
    public nuint Ranges;
    public nuint Bytes;
    public ulong ByteCount;
}

/// <summary>Parked-scene store telemetry matching <c>progpu_native_scene_store_metrics</c> (24 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct NativeSceneStoreMetrics
{
    public uint StructSize;
    public uint KeptSceneCount;
    public ulong KeptSceneBytes;
    public ulong BudgetBytes;
}

/// <summary>Page upload shift telemetry matching <c>progpu_native_upload_counters</c> (56 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct NativeUploadCounters
{
    public uint StructSize;
    private uint _reserved;
    public ulong UploadedBytes;
    public ulong ShiftedBytes;
    public ulong UploadNanoseconds;
    public ulong ShiftedNanoseconds;
    public ulong CountingNanoseconds;
    public ulong CountingInEncodeNanoseconds;
}

/// <summary>Per-owner GPU/CPU memory breakdown matching <c>progpu_native_memory_census</c> (448 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct NativeMemoryCensus
{
    public const int OwnerCapacity = 20;

    public uint StructSize;
    public uint OwnerCount;
    public fixed ulong Bytes[OwnerCapacity];
    public fixed ulong Objects[OwnerCapacity];
    public ulong BindGroups;
    public ulong RenderBundles;
    public ulong GlyphAtlasEdge;
    public ulong GlyphAtlasTiles;
    public ulong GlyphAtlasTileTexels;
    public ulong GlyphAtlasRowTexels;
    public ulong GlyphAtlasEpoch;
    public ulong GlyphAtlasGrowths;
    public ulong GlyphTilesRasterized;
    public ulong GlyphRasterUploadBytes;
    public ulong GlyphRasterBatches;
    public ulong GlyphTilesReused;
    public ulong GlyphAtlasClears;
    public ulong PathAtlasEdge;
    public ulong PathAtlasTiles;
}

/// <summary>Host-readable frame &amp; total counters matching <c>progpu_native_frame_counters</c> (256 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct NativeFrameCounters
{
    public uint StructSize;
    private uint _reserved;
    public ulong FrameIndex;
    public ulong RenderPipelinesCreated;
    public ulong ComputePipelinesCreated;
    public ulong PipelineCreateNanoseconds;
    public ulong ShaderModulesCreated;
    public ulong ShaderModuleCreateNanoseconds;
    public ulong RenderPipelinesTotal;
    public ulong ComputePipelinesTotal;
    public ulong ShaderModulesTotal;
    public ulong BufferUploadBytes;
    public ulong BufferWriteCount;
    public ulong TextureUploadBytes;
    public ulong TextureWriteCount;
    public ulong PageShiftBytes;
    public ulong RenderPassCount;
    public ulong ComputePassCount;
    public ulong DrawCallCount;
    public ulong DispatchCount;
    public ulong RenderBundlesReplayed;
    public ulong RenderBundlesEncoded;
    public ulong SubmitCount;
    public ulong EncodeNanoseconds;
    public ulong GlyphsRasterized;
    public ulong GlyphAtlasPages;
    public ulong GlyphAtlasEvictions;
    public ulong GlyphAtlasGrowths;
    public ulong GroupsReencoded;
    public ulong GroupsReused;
    public ulong GroupsRemoved;
    public ulong PrewarmWaits;
    public ulong PrewarmWaitNanoseconds;
}

/// <summary>Pipeline key manifest metrics matching <c>progpu_native_pipeline_record_info</c> (40 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct NativePipelineRecordInfo
{
    public uint StructSize;
    private uint _reserved;
    public ulong UsedKeys;
    public ulong StoredKeys;
    public ulong ReusedPipelines;
    public ulong KeyMismatches;
}

/// <summary>Worker pipeline prewarm progress matching <c>progpu_native_prewarm_status</c> (40 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct NativePrewarmStatus
{
    public uint StructSize;
    public uint Running;
    public ulong Queued;
    public ulong Made;
    public ulong Skipped;
    public ulong Nanoseconds;

    public bool IsRunning => Running != 0U;
}
