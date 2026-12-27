using ProGPU.Backend;
using ProGPU.Browser;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using Silk.NET.Windowing;
using System.Reflection;
using Xunit;

namespace ProGPU.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WgpuContextLossCollection
{
    public const string Name = nameof(WgpuContextLossCollection);
}

[Collection(WgpuContextLossCollection.Name)]
public sealed class WgpuContextTests
{
    [Theory]
    [InlineData(false, 7, false, 1)]
    [InlineData(false, 0, true, 1)]
    [InlineData(true, 7, true, 8)]
    [InlineData(true, 0, true, 1)]
    public unsafe void NativeQueueCompletionNeverUsesTimedBlockingPoll(
        bool wait, int pendingPolls, bool expected, int expectedCalls)
    {
        var state = new QueuePollProbe { PendingPolls = pendingPolls };
        bool completed = WgpuContext.PollNativeQueueCompletion(
            (Device*)&state, &PollQueueProbe, wait);
        Assert.Equal(expected, completed);
        Assert.Equal(expectedCalls, state.Calls);
        Assert.Equal(0u, state.WaitFlags);
    }

    private struct QueuePollProbe
    {
        public int PendingPolls;
        public int Calls;
        public uint WaitFlags;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SurfaceConfigurationWaitsForTheSubmissionRenderLock(int entrypoint)
    {
        using var started = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        using var context = new WgpuContext();
        Task<bool> configuration;
        System.Threading.Monitor.Enter(context.RenderLock);
        try
        {
            configuration = Task.Run(() =>
            {
                started.Set();
                bool result;
                if (entrypoint == 0) result = context.TryConfigureSwapChain(640, 480);
                else if (entrypoint == 1) result = context.TryReconfigureIfNeeded(640, 480);
                else if (entrypoint == 3) result = context.TryReconfigureIfNeeded(640, 480, waitForNativeCompletion: false);
                else if (entrypoint == 4) result = context.TryReconfigureIfNeeded(640, 480, waitForNativeCompletion: true);
                else
                {
                    context.ReconfigureIfNeeded(640, 480);
                    result = false;
                }
                returned.Set();
                return result;
            });
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(returned.Wait(TimeSpan.FromMilliseconds(250)));
        }
        finally
        {
            System.Threading.Monitor.Exit(context.RenderLock);
        }
        // No fake surface/device pointers: admission still rejects an
        // uninitialized context after acquiring the real production lock.
        Assert.False(await configuration.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(returned.IsSet);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(
        CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe uint PollQueueProbe(Device* device, uint wait, void* token)
    {
        var state = (QueuePollProbe*)device;
        state->WaitFlags |= wait;
        return ++state->Calls > state->PendingPolls ? 1u : 0u;
    }

    [Theory]
    [InlineData(SurfaceGetCurrentTextureStatus.Timeout)]
    [InlineData(SurfaceGetCurrentTextureStatus.Outdated)]
    [InlineData(SurfaceGetCurrentTextureStatus.Lost)]
    public void RecoverableSurfaceAcquisitionRequestsAnotherFrame(
        SurfaceGetCurrentTextureStatus status)
    {
        using var context = new WgpuContext();
        Assert.True(context.HandleSurfaceAcquisitionFailure(status));
        Assert.False(context.IsDeviceLost);
    }

    [Fact]
    public void SurfaceDeviceLossIsTerminalAndDoesNotPoisonIndependentContexts()
    {
        using var lost = new WgpuContext();
        using var independent = new WgpuContext();
        Assert.False(lost.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.DeviceLost));
        Assert.True(lost.IsDeviceLost);
        Assert.False(independent.IsDeviceLost);
        Assert.False(lost.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.Timeout));
        Assert.False(lost.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.Outdated));
        Assert.False(lost.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.Lost));
    }

    [Fact]
    public void SurfaceAcquisitionDoesNotSilentlyRetryMemoryOrContractFailures()
    {
        using var context = new WgpuContext();
        Assert.Throws<OutOfMemoryException>(() =>
            context.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.OutOfMemory));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            context.HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus.Success));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            context.HandleSurfaceAcquisitionFailure((SurfaceGetCurrentTextureStatus)int.MaxValue));
        Assert.False(context.IsDeviceLost);
    }

    [Fact]
    public void SilkNativeContextsShareProcessWideRenderLock()
    {
        using var first = new WgpuContext();
        using var second = new WgpuContext();

        Assert.Same(first.RenderLock, second.RenderLock);
    }

    [Fact]
    public unsafe void BrowserContextsKeepIndependentRenderLocks()
    {
        using var firstApi = new BrowserWebGpuApi();
        using var secondApi = new BrowserWebGpuApi();
        using var first = new WgpuContext();
        using var second = new WgpuContext();

        first.InitializeExternal(
            firstApi,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            BrowserWebGpuApi.SurfaceHandle,
            TextureFormat.Bgra8Unorm);
        second.InitializeExternal(
            secondApi,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            BrowserWebGpuApi.SurfaceHandle,
            TextureFormat.Bgra8Unorm);

        Assert.NotSame(first.RenderLock, second.RenderLock);
    }

    [Fact]
    public void DeviceLossInvalidatesExistingContextsButNotReplacements()
    {
        var existing = new WgpuContext();

        Assert.False(existing.IsDeviceLost);

        WgpuContext.RaiseWebGpuDeviceLost(
            DeviceLostReason.Destroyed,
            "normal disposal");

        Assert.False(existing.IsDeviceLost);

        WgpuContext.RaiseWebGpuDeviceLost(
            DeviceLostReason.Unknown,
            "synthetic test loss");

        Assert.True(existing.IsDeviceLost);
        Assert.False(existing.IsInitialized);
        Assert.False(new WgpuContext().IsDeviceLost);
    }

    [Fact]
    public unsafe void ExactDeviceLossDoesNotPoisonIndependentContexts()
    {
        using var firstApi = new BrowserWebGpuApi();
        using var secondApi = new BrowserWebGpuApi();
        using var first = new WgpuContext();
        using var second = new WgpuContext();
        first.InitializeExternal(
            firstApi,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            BrowserWebGpuApi.SurfaceHandle,
            TextureFormat.Bgra8Unorm);
        second.InitializeExternal(
            secondApi,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            BrowserWebGpuApi.SurfaceHandle,
            TextureFormat.Bgra8Unorm);

        first.ReportDeviceLost(
            DeviceLostReason.Unknown,
            "synthetic exact-device loss");

        Assert.True(first.IsDeviceLost);
        Assert.False(first.IsInitialized);
        Assert.False(second.IsDeviceLost);
        Assert.True(second.IsInitialized);
    }

    [Fact]
    public unsafe void LostDeviceRejectsQueueSubmissionBeforeNativeCall()
    {
        var submissions = 0;
        using var api = new BrowserWebGpuApi(_ => submissions++);
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext();
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);
        context.ReportDeviceLost(
            DeviceLostReason.Unknown,
            "synthetic exact-device loss");
        WgpuDeviceLostException exception = Assert.Throws<WgpuDeviceLostException>(
            () =>
            {
                CommandBuffer* command = (CommandBuffer*)1;
                context.Submit(1, &command);
            });

        Assert.Contains("lost WebGPU device", exception.Message);
        Assert.Equal(0, submissions);
    }

    [Fact]
    public unsafe void ExternalNativeDeviceUsesTypedPollingAndOwnership()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        var context = new WgpuContext();

        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm,
            supportsTextureFormatsTier1: true,
            adapterBackendType: BackendType.Metal,
            adapterName: "Test Dawn Metal",
            adapterType: AdapterType.IntegratedGpu,
            adapterDriverDescription: "Test Metal Driver",
            adapterVendorId: 0x106B,
            adapterDeviceId: 0x1234);

        Assert.True(context.IsInitialized);
        Assert.Equal(WgpuBackendKind.DawnNative, context.BackendKind);
        Assert.Equal(BackendType.Metal, context.AdapterBackendType);
        Assert.Equal("Test Dawn Metal", context.AdapterName);
        Assert.Equal(
            new WgpuAdapterSelectionDiagnostics(
                "Test Dawn Metal",
                BackendType.Metal,
                AdapterType.IntegratedGpu,
                "Test Metal Driver",
                0x106B,
                0x1234,
                false,
                WgpuAdapterSelectionReason.ExternalNativeHost),
            context.AdapterSelectionDiagnostics);
        Assert.True(context.SupportsTextureFormatsTier1);

        context.PollDevice(wait: false);
        context.WaitIdle();

        Assert.Equal(1, lifetime.NonBlockingPollCount);
        Assert.Equal(1, lifetime.WaitingPollCount);

        context.Dispose();

        Assert.True(lifetime.IsDisposed);
        Assert.Equal(2, lifetime.WaitingPollCount);
        Assert.False(context.IsInitialized);
    }

    [Fact]
    public async Task QueueSubmissionWaitsForDeviceRenderLock()
    {
        using var submitStarting = new ManualResetEventSlim();
        using var queueEntered = new ManualResetEventSlim();
        using var releaseQueue = new ManualResetEventSlim();
        using var api = new BrowserWebGpuApi(_ =>
        {
            queueEntered.Set();
            Assert.True(releaseQueue.Wait(TimeSpan.FromSeconds(5)));
        });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext();
        unsafe
        {
            context.InitializeExternalNativeDevice(
                api,
                lifetime,
                BrowserWebGpuApi.DeviceHandle,
                BrowserWebGpuApi.QueueHandle,
                TextureFormat.Bgra8Unorm);
        }

        Task submitTask;
        System.Threading.Monitor.Enter(context.RenderLock);
        try
        {
            submitTask = Task.Run(() =>
            {
                submitStarting.Set();
                unsafe
                {
                    var commandBuffer = (CommandBuffer*)1;
                    context.Submit(1, &commandBuffer);
                }
            });
            Assert.True(submitStarting.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(queueEntered.Wait(TimeSpan.FromMilliseconds(250)));
        }
        finally
        {
            System.Threading.Monitor.Exit(context.RenderLock);
            releaseQueue.Set();
        }

        await submitTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(queueEntered.IsSet);
    }

    [Fact]
    public unsafe void PendingWebGpuReferenceCleanupDoesNotWaitForTheQueue()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext();
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);
        using (var texture = new GpuTexture(
                   context,
                   4,
                   4,
                   TextureFormat.Rgba8Unorm,
                   TextureUsage.TextureBinding | TextureUsage.CopyDst))
        {
        }

        context.CleanupPendingResources();

        Assert.Equal(0, lifetime.WaitingPollCount);
        Assert.Empty(context.PendingTextureViews);
        Assert.Empty(context.PendingTextures);
    }

    [Fact]
    public unsafe void ExternalTextureOwnerCleanupWaitsForTheQueue()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext();
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);
        var owner = new RecordingDisposable();
        context.QueueExternalTextureOwnerDisposal(owner);

        context.CleanupPendingResources();

        Assert.Equal(1, lifetime.WaitingPollCount);
        Assert.True(owner.IsDisposed);
    }

    [Fact]
    public unsafe void DeferredWebGpuReferenceCleanupDrainsAtABoundedInterval()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext();
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);

        for (var index = 0; index < 64; index++)
        {
            using (var texture = new GpuTexture(
                       context,
                       4,
                       4,
                       TextureFormat.Rgba8Unorm,
                       TextureUsage.TextureBinding | TextureUsage.CopyDst))
            {
            }

            var commandBuffer = (CommandBuffer*)1;
            context.Submit(1, &commandBuffer);
            context.CleanupPendingResources();
            if (index < 63)
            {
                Assert.Equal(0, lifetime.WaitingPollCount);
            }

            Assert.Equal(
                index < 7 ? 0 : Math.Min(7, (index + 1) / 8),
                lifetime.NonBlockingPollCount);
        }

        Assert.Equal(1, lifetime.WaitingPollCount);
        Assert.Equal(7, lifetime.NonBlockingPollCount);
    }

    [Fact]
    public unsafe void DeferredQueueSubmissionBoundCanBeConfiguredByHost()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext
        {
            MaximumDeferredQueueSubmissions = 2
        };
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);

        var commandBuffer = (CommandBuffer*)1;
        context.Submit(1, &commandBuffer);
        context.CleanupPendingResources();

        Assert.Equal(0, lifetime.WaitingPollCount);

        context.Submit(1, &commandBuffer);
        context.CleanupPendingResources();

        Assert.Equal(1, lifetime.WaitingPollCount);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => context.MaximumDeferredQueueSubmissions = 0);
    }

    [Fact]
    public unsafe void ExplicitQueueWaitResetsDeferredSubmissionWindow()
    {
        using var api = new BrowserWebGpuApi(_ => { });
        var lifetime = new RecordingExternalDeviceLifetime();
        using var context = new WgpuContext
        {
            MaximumDeferredQueueSubmissions = 2
        };
        context.InitializeExternalNativeDevice(
            api,
            lifetime,
            BrowserWebGpuApi.DeviceHandle,
            BrowserWebGpuApi.QueueHandle,
            TextureFormat.Bgra8Unorm);

        var commandBuffer = (CommandBuffer*)1;
        context.Submit(1, &commandBuffer);
        context.WaitIdle();
        context.Submit(1, &commandBuffer);
        context.CleanupPendingResources();

        Assert.Equal(1, lifetime.WaitingPollCount);

        context.Submit(1, &commandBuffer);
        context.CleanupPendingResources();

        Assert.Equal(2, lifetime.WaitingPollCount);
    }

    [Fact]
    public void Tier1TextureFormatsFailBeforeBackendAllocationWhenUnsupported()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        Assert.False(
            context.SupportsTextureFormatsTier1);
        NotSupportedException error =
            Assert.Throws<NotSupportedException>(
                () => new GpuTexture(
                    context,
                    4,
                    4,
                    ProGpuTextureFormats.R16Unorm,
                    TextureUsage.TextureBinding));

        Assert.Contains(
            "texture-formats-tier1",
            error.Message,
            StringComparison.Ordinal);
        Assert.NotEqual(
            ProGpuTextureFormats.R16Unorm,
            ProGpuTextureFormats.RG16Unorm);
    }

    [Fact]
    public unsafe void ExternalTextureOwnerIsReleasedOnlyAfterGpuQueueCleanup()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D
            {
                Width = 4,
                Height = 4,
                DepthOrArrayLayers = 1
            },
            Format = TextureFormat.Rgba8Unorm,
            MipLevelCount = 1,
            SampleCount = 1
        };
        Texture* nativeTexture =
            context.Api.DeviceCreateTexture(
                context.Device,
                &descriptor);
        Assert.True(nativeTexture != null);
        var owner = new RecordingDisposable();
        var texture = GpuTexture.WrapOwnedExternal(
            context,
            nativeTexture,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding,
            externalOwner: owner);

        texture.Dispose();

        Assert.False(owner.IsDisposed);
        Assert.Single(context.PendingExternalTextureOwners);
        Assert.Single(context.PendingTextures);
        Assert.Single(context.PendingTextureViews);

        context.CleanupPendingResources();

        Assert.True(owner.IsDisposed);
        Assert.Empty(context.PendingExternalTextureOwners);
    }

    [Fact]
    public unsafe void WrappedExternalTextureAdvancesContentVersionAfterViewCreation()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D
            {
                Width = 1,
                Height = 1,
                DepthOrArrayLayers = 1
            },
            Format = TextureFormat.Rgba8Unorm,
            MipLevelCount = 1,
            SampleCount = 1
        };
        Texture* nativeTexture = context.Api.DeviceCreateTexture(context.Device, &descriptor);
        Assert.True(nativeTexture != null);
        var contentVersion = context.TextureContentVersion;

        using var texture = GpuTexture.WrapOwnedExternal(
            context,
            nativeTexture,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding);

        Assert.Equal(1u, texture.Generation);
        Assert.Equal(1u, texture.ViewGeneration);
        Assert.Equal(contentVersion + 1, context.TextureContentVersion);
    }

    [Fact]
    public unsafe void ContextDisposalReleasesLiveExternalTextureOwner()
    {
        var context = new WgpuContext();
        context.Initialize(null);
        var descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D
            {
                Width = 4,
                Height = 4,
                DepthOrArrayLayers = 1
            },
            Format = TextureFormat.Rgba8Unorm,
            MipLevelCount = 1,
            SampleCount = 1
        };
        Texture* nativeTexture =
            context.Api.DeviceCreateTexture(
                context.Device,
                &descriptor);
        Assert.True(nativeTexture != null);
        var owner = new RecordingDisposable();
        var texture = GpuTexture.WrapOwnedExternal(
            context,
            nativeTexture,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding,
            externalOwner: owner);

        context.Dispose();

        Assert.True(texture.IsDisposed);
        Assert.True(owner.IsDisposed);
        texture.Dispose();
    }

    [Fact]
    public void FailedExternalTextureImportLeavesNativeOwnerWithCaller()
    {
        using var context = new WgpuContext();
        var importer = new RejectingExternalTextureImporter();
        context.SetExternalTextureImporter(importer);
        var owner = new RecordingDisposable();
        var descriptor = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.IOSurface,
            1,
            4,
            4,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);

        bool imported = context.TryImportExternalTexture(
            in descriptor,
            owner,
            out GpuTexture texture);

        Assert.False(imported);
        Assert.Null(texture);
        Assert.False(owner.IsDisposed);
        Assert.Same(context, importer.LastContext);
    }

    [Fact]
    public void ChooseSurfaceFormat_PrefersNonSrgbRgbaOverSrgbFirstEntry()
    {
        TextureFormat selected = WgpuContext.ChooseSurfaceFormat(
            [TextureFormat.Rgba8UnormSrgb, TextureFormat.Rgba8Unorm]);

        Assert.Equal(TextureFormat.Rgba8Unorm, selected);
    }

    [Fact]
    public void ChooseSurfaceFormat_PrefersBgraNonSrgbWhenBothEncodedFormatsExist()
    {
        TextureFormat selected = WgpuContext.ChooseSurfaceFormat(
            [TextureFormat.Rgba8Unorm, TextureFormat.Bgra8Unorm]);

        Assert.Equal(TextureFormat.Bgra8Unorm, selected);
    }

    [Fact]
    public void ChooseSurfaceFormat_FallsBackToFirstAdvertisedFormat()
    {
        TextureFormat selected = WgpuContext.ChooseSurfaceFormat(
            [TextureFormat.Rgba16float, TextureFormat.Rgba8UnormSrgb]);

        Assert.Equal(TextureFormat.Rgba16float, selected);
    }

    [Fact]
    public unsafe void SharedSurfaceRejectsUninitializedDeviceOwnerWithoutMutatingContext()
    {
        using var owner = new WgpuContext();
        using var surface = new WgpuContext();
        var window = DispatchProxy.Create<IWindow, DefaultDispatchProxy>();

        Assert.Throws<InvalidOperationException>(() => surface.InitializeSharedDevice(window, owner));
        Assert.True(surface.Instance == null);
        Assert.True(surface.Adapter == null);
        Assert.True(surface.Device == null);
        Assert.True(surface.Queue == null);
        Assert.True(surface.Surface == null);
        Assert.False(owner.SharesDeviceWith(surface));
    }

    [Fact]
    public unsafe void SharedSurfaceRejectsLostOwnerBeforeAccessingNativeWindow()
    {
        using var owner = new WgpuContext();
        using var surface = new WgpuContext();
        owner.ReportDeviceLost(DeviceLostReason.Unknown, "Shared owner recovery fixture.");
        var window = DispatchProxy.Create<IWindow, DefaultDispatchProxy>();
        var error = Assert.Throws<WgpuDeviceLostException>(() => surface.InitializeSharedDevice(window, owner));
        Assert.Contains("lost WebGPU device", error.Message);
        Assert.True(surface.Instance == null);
        Assert.True(surface.Device == null);
        Assert.True(surface.Queue == null);
        Assert.True(surface.Surface == null);
        Assert.False(surface.IsDeviceLost);
    }

    [Fact]
    public void InitializedContextHasStableTypedDeviceIdentity()
    {
        using var first = new WgpuContext();
        using var second = new WgpuContext();
        first.Initialize(null);
        second.Initialize(null);

        Assert.True(first.SharesDeviceWith(first));
        Assert.False(first.SharesDeviceWith(second));
        Assert.False(second.SharesDeviceWith(first));
    }

    [Fact]
    public unsafe void ImmutableLayoutsAreSharedAndReferenceCountedPerDevice()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var bindGroupKey = new WgpuDeviceResourceKey(
            "ProGPU.Tests",
            "UniformLayout");
        var pipelineKey = new WgpuDeviceResourceKey(
            "ProGPU.Tests",
            "UniformPipelineLayout");
        var entry = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = 16
            }
        };
        var bindGroupDescriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 1,
            Entries = &entry
        };

        using var firstBindGroupLayout =
            context.AcquireSharedBindGroupLayout(
                bindGroupKey,
                &bindGroupDescriptor);
        using var secondBindGroupLayout =
            context.AcquireSharedBindGroupLayout(
                bindGroupKey,
                &bindGroupDescriptor);

        Assert.True(
            firstBindGroupLayout.Handle ==
            secondBindGroupLayout.Handle);
        Assert.Equal(1, context.CachedDeviceBindGroupLayoutCount);

        BindGroupLayout* bindGroupLayout =
            firstBindGroupLayout.Handle;
        var layouts = stackalloc BindGroupLayout*[1];
        layouts[0] = bindGroupLayout;
        var pipelineDescriptor = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts
        };
        using var firstPipelineLayout =
            context.AcquireSharedPipelineLayout(
                pipelineKey,
                &pipelineDescriptor);
        using var secondPipelineLayout =
            context.AcquireSharedPipelineLayout(
                pipelineKey,
                &pipelineDescriptor);

        Assert.True(
            firstPipelineLayout.Handle ==
            secondPipelineLayout.Handle);
        Assert.Equal(1, context.CachedDevicePipelineLayoutCount);

        firstPipelineLayout.Dispose();
        firstBindGroupLayout.Dispose();

        Assert.Equal(1, context.CachedDevicePipelineLayoutCount);
        Assert.Equal(1, context.CachedDeviceBindGroupLayoutCount);

        secondPipelineLayout.Dispose();
        secondBindGroupLayout.Dispose();

        Assert.Equal(0, context.CachedDevicePipelineLayoutCount);
        Assert.Equal(0, context.CachedDeviceBindGroupLayoutCount);
        context.CleanupPendingResources();
    }

    [Fact]
    public unsafe void SharedLayoutKeyRejectsAbiCollision()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var key = new WgpuDeviceResourceKey(
            "ProGPU.Tests",
            "Collision");
        var firstEntry = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform
            }
        };
        var secondEntry = firstEntry;
        secondEntry.Buffer.Type =
            BufferBindingType.ReadOnlyStorage;
        var firstDescriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 1,
            Entries = &firstEntry
        };
        var secondDescriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 1,
            Entries = &secondEntry
        };
        using var lease = context.AcquireSharedBindGroupLayout(
            key,
            &firstDescriptor);

        InvalidOperationException? error = null;
        try
        {
            using var unexpected =
                context.AcquireSharedBindGroupLayout(
                    key,
                    &secondDescriptor);
        }
        catch (InvalidOperationException exception)
        {
            error = exception;
        }

        Assert.NotNull(error);
        Assert.Contains(
            "different ABI",
            error.Message,
            StringComparison.Ordinal);
    }
    [Fact]
    public void VsyncOffUsesImmediateWhenSurfaceAdvertisesIt()
    {
        var selected = WgpuContext.ChoosePresentMode(
            vsync: false,
            [PresentMode.Fifo, PresentMode.Immediate]);

        Assert.Equal(PresentMode.Immediate, selected);
    }

    [Fact]
    public void VsyncOffFallsBackToAdvertisedPresentModeWhenImmediateIsAbsent()
    {
        var selected = WgpuContext.ChoosePresentMode(
            vsync: false,
            [PresentMode.Fifo]);

        Assert.Equal(PresentMode.Fifo, selected);
    }

    private sealed class RecordingExternalDeviceLifetime
        : IWebGpuExternalDeviceLifetime
    {
        public int NonBlockingPollCount { get; private set; }
        public int WaitingPollCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public void Poll(bool wait)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (wait)
            {
                WaitingPollCount++;
            }
            else
            {
                NonBlockingPollCount++;
            }
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    [Fact]
    public void VsyncOnPrefersFifoWhenSurfaceAdvertisesIt()
    {
        var selected = WgpuContext.ChoosePresentMode(
            vsync: true,
            [PresentMode.Immediate, PresentMode.Fifo]);

        Assert.Equal(PresentMode.Fifo, selected);
    }

    [Fact]
    public void SurfaceConfigurationRequiresEveryCapabilityInventory()
    {
        Assert.True(WgpuContext.CanConfigureSurface(
            [TextureFormat.Bgra8Unorm],
            [CompositeAlphaMode.Opaque],
            [PresentMode.Fifo]));
        Assert.False(WgpuContext.CanConfigureSurface(
            [],
            [CompositeAlphaMode.Opaque],
            [PresentMode.Fifo]));
        Assert.False(WgpuContext.CanConfigureSurface(
            [TextureFormat.Bgra8Unorm],
            [],
            [PresentMode.Fifo]));
        Assert.False(WgpuContext.CanConfigureSurface(
            [TextureFormat.Bgra8Unorm],
            [CompositeAlphaMode.Opaque],
            []));
    }

    [Theory]
    [InlineData(15, 16u, 16u, 4u, true)]
    [InlineData(16, 16u, 16u, 4u, false)]
    [InlineData(16, 17u, 17u, 4u, true)]
    [InlineData(16, 17u, 16u, 4u, false)]
    [InlineData(16, 17u, 17u, 3u, false)]
    public void WpfShaderEffectMaskBindingFollowsDeviceLimits(
        int activeSamplerRegisterCount,
        uint maxSampledTexturesPerShaderStage,
        uint maxSamplersPerShaderStage,
        uint maxBindGroups,
        bool expected)
    {
        var canBind = WgpuContext.CanBindWpfShaderEffectMask(
            activeSamplerRegisterCount,
            maxSampledTexturesPerShaderStage,
            maxSamplersPerShaderStage,
            maxBindGroups);

        Assert.Equal(expected, canBind);
    }

    [Fact]
    public void PendingResourceSnapshotDropsDuplicateAndZeroPointers()
    {
        var method = typeof(WgpuContext).GetMethod(
            "SnapshotPendingResourcePointers",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var pending = new List<IntPtr>
        {
            new(1),
            new(2),
            IntPtr.Zero,
            new(1),
            new(3),
            new(2)
        };

        var context = new WgpuContext();
        var snapshot = method.Invoke(context, [pending]);
        Assert.NotNull(snapshot);

        var length = Assert.IsType<int>(snapshot.GetType().GetProperty("Length")!.GetValue(snapshot));
        Assert.Equal(3, length);
        Assert.IsAssignableFrom<IDisposable>(snapshot).Dispose();
    }

    [Fact]
    public unsafe void GpuTextureFinalizerDoesNotQueueResourcesAgainWhenOwnerDisposesLater()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var texture = new GpuTexture(
            context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Finalizer idempotence test");
        var finalizeResources = typeof(GpuTexture).GetMethod(
            "FinalizeResources",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(finalizeResources);

        finalizeResources.Invoke(texture, null);

        Assert.True(texture.IsDisposed);
        Assert.True(texture.TexturePtr == null);
        Assert.True(texture.ViewPtr == null);
        Assert.Single(context.PendingTextures);
        Assert.Single(context.PendingTextureViews);

        texture.Dispose();

        Assert.Single(context.PendingTextures);
        Assert.Single(context.PendingTextureViews);
        context.CleanupPendingResources();
        GC.SuppressFinalize(texture);
    }

    [Fact]
    public void GpuTextureFinalizerToleratesPartiallyConstructedInstance()
    {
        var texture = (GpuTexture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            typeof(GpuTexture));
        var finalizeResources = typeof(GpuTexture).GetMethod(
            "FinalizeResources",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(finalizeResources);

        finalizeResources.Invoke(texture, null);

        Assert.True(texture.IsDisposed);
        GC.SuppressFinalize(texture);
    }

    private class DefaultDispatchProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.ReturnType == typeof(void))
            {
                return null;
            }

            return targetMethod?.ReturnType.IsValueType == true
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }

    private sealed class RecordingDisposable : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            Assert.False(IsDisposed);
            IsDisposed = true;
        }
    }

    private sealed class RejectingExternalTextureImporter :
        IProGpuExternalTextureImporter
    {
        public WgpuContext? LastContext { get; private set; }

        public bool TryImportExternalTexture(
            WgpuContext targetContext,
            in ProGpuExternalTextureDescriptor descriptor,
            IDisposable nativeOwner,
            out GpuTexture texture)
        {
            LastContext = targetContext;
            texture = null!;
            return false;
        }
    }

    [Fact]
    public unsafe void VerifyShaderModuleFailsClosedWhenNativeCompilationInfoIsUnavailable()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var codePtr = SilkMarshal.StringToPtr(
            """
            @vertex
            fn vs_main() -> @builtin(position) vec4<f32> {
                return vec4<f32>(0.0, 0.0, 0.0, 1.0);
            }

            @fragment
            fn fs_main() -> @location(0) vec4<f32> {
                return vec4<f32>(missing_symbol, 0.0, 0.0, 1.0);
            }
            """);
        var labelPtr = SilkMarshal.StringToPtr("InvalidWgslVerificationTest");
        ShaderModule* module = null;

        try
        {
            var wgslDesc = new ShaderModuleWGSLDescriptor
            {
                Chain = new ChainedStruct
                {
                    Next = null,
                    SType = SType.ShaderModuleWgslDescriptor
                },
                Code = (byte*)codePtr
            };

            var desc = new ShaderModuleDescriptor
            {
                NextInChain = (ChainedStruct*)&wgslDesc,
                Label = (byte*)labelPtr
            };

            module = context.Wgpu.DeviceCreateShaderModule(context.Device, &desc);
            Assert.True(module != null, "Expected WebGPU to create an invalid shader module so verification can exercise the unsupported-diagnostics path.");

            Assert.Equal(
                ShaderModuleVerificationStatus.Unavailable,
                context.GetShaderModuleVerificationStatus(module, out string errors));
            Assert.Contains("verification is unavailable", errors, StringComparison.Ordinal);
            Assert.False(context.VerifyShaderModule(module, out errors));
            Assert.Contains("verification is unavailable", errors, StringComparison.Ordinal);
        }
        finally
        {
            if (module != null)
            {
                context.Wgpu.ShaderModuleRelease(module);
            }

            SilkMarshal.Free(codePtr);
            SilkMarshal.Free(labelPtr);
        }
    }

    [Fact]
    public void AdapterSelectionPolicyRanksHardwareStrictlyAboveCpuAndTagsSoftwareTelemetry()
    {
        var candidates = new (AdapterType Type, string Name, string Driver, uint DriverId)[]
        {
            (AdapterType.Cpu, "VROOOM (Vulkan Rust Out-of-Order Machine, W=64)", "VROOOM", WgpuAdapterSelectionPolicy.GoogleVrooomDriverId),
            (AdapterType.Cpu, "llvmpipe (LLVM 20.1.2, 256 bits)", "Mesa", 0u),
            (AdapterType.IntegratedGpu, "Intel Iris Xe", "Intel", 0u),
            (AdapterType.DiscreteGpu, "NVIDIA RTX 4090", "NVIDIA", 0u),
        };

        // Default discovery must rank DiscreteGpu > IntegratedGpu > Cpu (VK_ADD_DRIVER_FILES safety).
        int bestDefault = WgpuAdapterSelectionPolicy.SelectBestCandidateIndex(
            candidates,
            static c => (c.Type, c.Name, c.Driver, c.DriverId),
            forceFallbackAdapter: false,
            WgpuSoftwareDriverPreference.Auto);
        Assert.Equal(3, bestDefault);

        int discreteScore = WgpuAdapterSelectionPolicy.ScoreCandidate(
            AdapterType.DiscreteGpu, "NVIDIA", "NVIDIA", forceFallbackAdapter: false);
        int integratedScore = WgpuAdapterSelectionPolicy.ScoreCandidate(
            AdapterType.IntegratedGpu, "Intel", "Intel", forceFallbackAdapter: false);
        int vrooomDefaultScore = WgpuAdapterSelectionPolicy.ScoreCandidate(
            AdapterType.Cpu, "VROOOM", "VROOOM", forceFallbackAdapter: false, WgpuSoftwareDriverPreference.PreferVrooom, 39u);
        Assert.True(discreteScore > integratedScore);
        Assert.True(integratedScore > vrooomDefaultScore);

        // Forced software selection filters strictly to CPU and selects explicit VROOOM vs Lavapipe.
        int bestVrooom = WgpuAdapterSelectionPolicy.SelectBestCandidateIndex(
            candidates,
            static c => (c.Type, c.Name, c.Driver, c.DriverId),
            forceFallbackAdapter: true,
            WgpuSoftwareDriverPreference.PreferVrooom);
        Assert.Equal(0, bestVrooom);

        int bestLavapipe = WgpuAdapterSelectionPolicy.SelectBestCandidateIndex(
            candidates,
            static c => (c.Type, c.Name, c.Driver, c.DriverId),
            forceFallbackAdapter: true,
            WgpuSoftwareDriverPreference.PreferLavapipe);
        Assert.Equal(1, bestLavapipe);

        Assert.Equal(-1, WgpuAdapterSelectionPolicy.ScoreCandidate(
            AdapterType.DiscreteGpu, "NVIDIA", "NVIDIA", forceFallbackAdapter: true));
        Assert.Equal(-1, WgpuAdapterSelectionPolicy.ScoreCandidate(
            AdapterType.Cpu, "VROOOM", "VROOOM", forceFallbackAdapter: false, WgpuSoftwareDriverPreference.DisallowSoftware, 39u));

        // Software telemetry labels are disjoint from hardware qualification admission.
        var vrooomDiag = new WgpuAdapterSelectionDiagnostics(
            "VROOOM (Vulkan Rust Out-of-Order Machine, W=64)",
            BackendType.Vulkan,
            AdapterType.Cpu,
            "Vulkan Rust Out-of-Order Machine v0.1 (Cranelift Wave=64)",
            WgpuAdapterSelectionPolicy.GoogleVrooomVendorId,
            0x56520001u,
            false,
            WgpuAdapterSelectionReason.RequiredFallback);
        Assert.True(vrooomDiag.IsSoftwareAdapter);
        Assert.Equal(WgpuSoftwareDriverKind.GoogleVrooom, vrooomDiag.SoftwareDriverKind);
        Assert.Equal("[Software: Google VROOOM CPU 0.0.0.0]", vrooomDiag.SoftwareTelemetryTag);
        Assert.False(vrooomDiag.IsHardwareQualified);

        string observed = WgpuAdapterSelectionPolicy.FormatObservedPresentationPath("DawnVulkanXlib", vrooomDiag);
        Assert.Equal("DawnVulkanXlib [Software: Google VROOOM CPU 0.0.0.0]", observed);
        Assert.False(WgpuAdapterSelectionPolicy.IsHardwareQualificationAdmissible(observed, AdapterType.Cpu));
        Assert.False(WgpuAdapterSelectionPolicy.IsHardwareQualificationAdmissible(observed, AdapterType.DiscreteGpu));
        Assert.True(WgpuAdapterSelectionPolicy.IsHardwareQualificationAdmissible("DawnVulkanXlib", AdapterType.DiscreteGpu));

        // CLI argument parsing for --software-adapter and --software-driver.
        Assert.True(WgpuAdapterSelectionPolicy.TryParseCommandLineArguments(
            ["--software-adapter=vrooom"], out bool forced, out WgpuSoftwareDriverPreference pref));
        Assert.True(forced);
        Assert.Equal(WgpuSoftwareDriverPreference.PreferVrooom, pref);
    }
}
