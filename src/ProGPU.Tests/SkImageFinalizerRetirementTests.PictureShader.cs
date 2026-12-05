using System.Runtime.CompilerServices;
using ProGPU.Backend;
using ProGPU.Scene;
using Silk.NET.WebGPU;
using SkiaSharp;
using Xunit;

namespace ProGPU.Tests;

public sealed unsafe partial class SkImageFinalizerRetirementTests
{
    [Theory]
    [InlineData(false, 0)] // Direct abandoned SKPicture retaining SharedGpuTextureSource
    [InlineData(false, 1)] // Abandoned SKShader.CreatePicture retaining SharedGpuTextureSource
    [InlineData(false, 2)] // Abandoned nested WithLocalMatrix(SKShader.CreatePicture)
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void AbandonedPictureAndPictureShaderQueueRetainedTexturesWhileRenderLockIsHeld(
        bool useDawn, int ownerKind)
    {
        using var device = new OwnedDevice(useDawn);
        var observation = new Observation(device.Context);
        GpuTexture.OnDisposedWithDevice += observation.Notice;
        try
        {
            Exception? failure = null;
            var collector = new Thread(() =>
            {
                try { Collect(); }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true, Name = "Retained picture shader finalization" };
            bool completedWhileLocked;
            lock (device.Context.RenderLock)
            {
                DropPictureTextureOwner(observation, ownerKind, explicitDispose: false);
                collector.Start();
                completedWhileLocked = collector.Join(Deadline);
            }
            Assert.True(collector.Join(Deadline), "Picture finalization did not finish after releasing RenderLock.");
            Assert.True(completedWhileLocked, "A retained picture/shader finalizer waited for RenderLock.");
            Assert.Null(failure);
            Assert.Equal(1, observation.FinalizerNotifications);
            Assert.Equal(0, observation.CreatingNotifications);
            Assert.True(observation.Texture.IsDisposed);
            Assert.False(observation.Owner.IsAlive);
            lock (device.Context.DisposalLock)
            {
                Assert.Contains(observation.NativeTexture, device.Context.PendingTextures);
                Assert.Contains(observation.NativeView, device.Context.PendingTextureViews);
            }
            device.Context.CleanupPendingResources();
            GC.KeepAlive(observation.Texture);
        }
        finally { GpuTexture.OnDisposedWithDevice -= observation.Notice; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AbandonedPictureShaderQueuesRetainedGpuBufferWhileRenderLockIsHeld(bool useDawn)
    {
        using var device = new OwnedDevice(useDawn);
        GpuBuffer buffer;
        nint nativeBuffer;
        WeakReference owner;
        Exception? failure = null;
        var collector = new Thread(() =>
        {
            try { Collect(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true, Name = "Retained picture buffer finalization" };
        bool completedWhileLocked;
        lock (device.Context.RenderLock)
        {
            (buffer, nativeBuffer, owner) = DropPictureBufferOwner(device.Context);
            collector.Start();
            completedWhileLocked = collector.Join(Deadline);
        }
        Assert.True(collector.Join(Deadline), "Picture buffer finalization did not finish after releasing RenderLock.");
        Assert.True(completedWhileLocked, "A retained picture shader buffer finalizer waited for RenderLock.");
        Assert.Null(failure);
        Assert.True(buffer.BufferPtr == null);
        Assert.False(owner.IsAlive);
        lock (device.Context.DisposalLock)
        {
            Assert.Contains(nativeBuffer, device.Context.PendingBuffers);
        }
        device.Context.CleanupPendingResources();
        GC.KeepAlive(buffer);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void ExplicitPictureAndPictureShaderDisposalKeepCreatingThreadNotification(
        bool useDawn, int ownerKind)
    {
        using var device = new OwnedDevice(useDawn);
        var observation = new Observation(device.Context);
        GpuTexture.OnDisposedWithDevice += observation.Notice;
        try
        {
            lock (device.Context.RenderLock)
                DropPictureTextureOwner(observation, ownerKind, explicitDispose: true);
            Collect();
            Assert.Equal(1, observation.CreatingNotifications);
            Assert.Equal(0, observation.FinalizerNotifications);
            Assert.True(observation.Texture.IsDisposed);
            Assert.False(observation.Owner.IsAlive);
            device.Context.CleanupPendingResources();
            GC.KeepAlive(observation.Texture);
        }
        finally { GpuTexture.OnDisposedWithDevice -= observation.Notice; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropPictureTextureOwner(Observation observation, int ownerKind, bool explicitDispose)
    {
        var texture = new GpuTexture(
            observation.Context,
            2,
            2,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst | TextureUsage.CopySrc,
            "Picture shader finalization control");
        using var shared = new SharedGpuTextureSource(texture);
        var recorder = new GpuPictureRecorder();
        var ctx = recorder.BeginRecording(new Rect(0, 0, 2, 2));
        Assert.True(ctx.TryRetainTexture(shared, out var retained));
        Assert.Same(texture, retained);
        using var gpuPicture = recorder.EndRecording();
        var skPicture = new SKPicture(gpuPicture.Clone(), new SKRect(0, 0, 2, 2));

        SKObject owner;
        if (ownerKind == 0)
        {
            owner = skPicture;
        }
        else
        {
            var shader = SKShader.CreatePicture(skPicture, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            skPicture.Dispose();
            if (ownerKind == 2)
            {
                owner = shader.WithLocalMatrix(SKMatrix.CreateTranslation(1, 2));
                shader.Dispose();
            }
            else
            {
                owner = shader;
            }
        }

        // Retain the texture independently so its own finalizer cannot run first
        // and mask the picture/shader disposal path.
        observation.Texture = texture;
        observation.NativeTexture = (nint)texture.TexturePtr;
        observation.NativeView = (nint)texture.ViewPtr;
        Assert.NotEqual((nint)0, observation.NativeTexture);
        Assert.NotEqual((nint)0, observation.NativeView);
        observation.Owner = new WeakReference(owner, trackResurrection: true);
        if (explicitDispose) owner.Dispose();
        GC.KeepAlive(owner);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (GpuBuffer Buffer, nint NativeBuffer, WeakReference Owner) DropPictureBufferOwner(WgpuContext context)
    {
        var buffer = new GpuBuffer(context, 64, BufferUsage.CopyDst | BufferUsage.Uniform);
        nint nativeBuffer = (nint)buffer.BufferPtr;
        Assert.NotEqual((nint)0, nativeBuffer);

        var recorder = new GpuPictureRecorder();
        var ctx = recorder.BeginRecording(new Rect(0, 0, 2, 2));
        ctx.RetainResource(buffer);
        using var gpuPicture = recorder.EndRecording();
        using var skPicture = new SKPicture(gpuPicture.Clone(), new SKRect(0, 0, 2, 2));
        var shader = SKShader.CreatePicture(skPicture, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        var owner = new WeakReference(shader, trackResurrection: true);
        GC.KeepAlive(shader);
        return (buffer, nativeBuffer, owner);
    }
}
