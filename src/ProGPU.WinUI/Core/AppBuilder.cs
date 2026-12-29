using System;
using Silk.NET.Windowing;
using Microsoft.UI.Xaml.HotReload;
using ProGPU.Backend;
using ProGPU.Rendering.Abstractions;
using ProGPU.Windowing.Abstractions;
using ProGPU.WinUI.Platform;

namespace Microsoft.UI.Xaml;

public class AppBuilder<TApp> where TApp : Application, new()
{
    private string _title = "ProGPU Application";
    private int _width = 1280;
    private int _height = 800;
    private Func<NativeWindowHandle, uint, uint, WgpuContext>?
        _gpuContextFactory;
    private Func<ProGpuSurfaceHandle, WgpuContext>? _surfaceGpuContextFactory;
    private IProGpuWindowingPlatform? _windowingPlatform;
    private ProGpuWindowBackendKind _windowingBackend = ProGpuWindowBackendKind.Auto;
    private IProGpuRenderBackend? _renderBackend;
    private ProGpuRenderBackendKind _renderingBackend = ProGpuRenderBackendKind.Auto;

    public static AppBuilder<TApp> Configure()
    {
        return new AppBuilder<TApp>();
    }

    public AppBuilder<TApp> WithTitle(string title)
    {
        _title = title;
        return this;
    }

    public AppBuilder<TApp> WithSize(int width, int height)
    {
        _width = width;
        _height = height;
        return this;
    }

    /// <summary>
    /// Configures a host-specific WebGPU device and presentation surface
    /// after the native window exists but before compositor initialization.
    /// </summary>
    public AppBuilder<TApp> WithGpuContextFactory(
        Func<NativeWindowHandle, uint, uint, WgpuContext> factory)
    {
        _gpuContextFactory =
            factory ??
            throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>
    /// Configures a Silk.NET-free WebGPU context factory accepting a <see cref="ProGpuSurfaceHandle"/>.
    /// </summary>
    public AppBuilder<TApp> WithSurfaceGpuContextFactory(
        Func<ProGpuSurfaceHandle, WgpuContext> factory)
    {
        _surfaceGpuContextFactory =
            factory ??
            throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>
    /// Selects an explicit pluggable windowing provider (for example <c>FerroWindowingPlatform.Instance</c>).
    /// </summary>
    public AppBuilder<TApp> WithWindowingPlatform(
        IProGpuWindowingPlatform platform,
        ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto)
    {
        _windowingPlatform = platform ?? throw new ArgumentNullException(nameof(platform));
        _windowingBackend = backend == ProGpuWindowBackendKind.Auto ? platform.BackendKind : backend;
        return this;
    }

    /// <summary>
    /// Selects a windowing backend kind resolved through <see cref="ProGpuWindowingRegistry"/>.
    /// </summary>
    public AppBuilder<TApp> WithWindowingBackend(ProGpuWindowBackendKind backend)
    {
        _windowingBackend = backend;
        return this;
    }

    /// <summary>
    /// Selects an explicit pluggable rendering provider (for example <c>FerroRenderBackend.Instance</c>).
    /// </summary>
    public AppBuilder<TApp> WithRenderingBackend(
        IProGpuRenderBackend renderBackend,
        ProGpuRenderBackendKind backend = ProGpuRenderBackendKind.Auto)
    {
        _renderBackend = renderBackend ?? throw new ArgumentNullException(nameof(renderBackend));
        _renderingBackend = backend == ProGpuRenderBackendKind.Auto ? renderBackend.BackendKind : backend;
        return this;
    }

    /// <summary>
    /// Selects a rendering backend kind resolved through <see cref="ProGpuRenderingRegistry"/>.
    /// </summary>
    public AppBuilder<TApp> WithRenderingBackend(ProGpuRenderBackendKind backend)
    {
        _renderingBackend = backend;
        return this;
    }

    /// <summary>
    /// Configures the application to run on the standalone FerroUI windowing and rendering backend
    /// registered in <see cref="ProGpuWindowingRegistry"/> / <see cref="ProGpuRenderingRegistry"/>.
    /// </summary>
    public AppBuilder<TApp> UseFerroUI(
        ProGpuWindowBackendKind windowBackend = ProGpuWindowBackendKind.Auto,
        ProGpuRenderBackendKind renderBackend = ProGpuRenderBackendKind.Auto)
    {
        _windowingBackend = windowBackend == ProGpuWindowBackendKind.Auto
            ? ProGpuWindowBackendKind.FerroUI
            : windowBackend;
        _renderingBackend = renderBackend;
        return this;
    }

    public AppRunner<TApp> Build()
    {
        return new AppRunner<TApp>(
            _title,
            _width,
            _height,
            _gpuContextFactory,
            _surfaceGpuContextFactory,
            _windowingPlatform,
            _windowingBackend,
            _renderBackend,
            _renderingBackend);
    }
}

public class AppRunner<TApp> where TApp : Application, new()
{
    private readonly string _title;
    private readonly int _width;
    private readonly int _height;
    private readonly Func<
        NativeWindowHandle,
        uint,
        uint,
        WgpuContext>? _gpuContextFactory;
    private readonly Func<ProGpuSurfaceHandle, WgpuContext>? _surfaceGpuContextFactory;
    private readonly IProGpuWindowingPlatform? _windowingPlatform;
    private readonly ProGpuWindowBackendKind _windowingBackend;
    private readonly IProGpuRenderBackend? _renderBackend;
    private readonly ProGpuRenderBackendKind _renderingBackend;

    internal AppRunner(
        string title,
        int width,
        int height,
        Func<NativeWindowHandle, uint, uint, WgpuContext>?
            gpuContextFactory,
        Func<ProGpuSurfaceHandle, WgpuContext>? surfaceGpuContextFactory = null,
        IProGpuWindowingPlatform? windowingPlatform = null,
        ProGpuWindowBackendKind windowingBackend = ProGpuWindowBackendKind.Auto,
        IProGpuRenderBackend? renderBackend = null,
        ProGpuRenderBackendKind renderingBackend = ProGpuRenderBackendKind.Auto)
    {
        _title = title;
        _width = width;
        _height = height;
        _gpuContextFactory = gpuContextFactory;
        _surfaceGpuContextFactory = surfaceGpuContextFactory;
        _windowingPlatform = windowingPlatform;
        _windowingBackend = windowingBackend;
        _renderBackend = renderBackend;
        _renderingBackend = renderingBackend;
    }

    public IProGpuWindowingPlatform? ConfiguredWindowingPlatform => _windowingPlatform;
    public ProGpuWindowBackendKind ConfiguredWindowingBackend => _windowingBackend;
    public IProGpuRenderBackend? ConfiguredRenderBackend => _renderBackend;
    public ProGpuRenderBackendKind ConfiguredRenderingBackend => _renderingBackend;

    /// <summary>
    /// Creates a <see cref="PluggableWindowHost"/> if a non-Silk.NET pluggable windowing provider
    /// is explicitly configured or requested via <c>PROGPU_WINDOWING_BACKEND</c>.
    /// Returns <see langword="null"/> when the default Silk.NET desktop loop should be used.
    /// </summary>
    public PluggableWindowHost? TryCreatePluggableWindowHost()
    {
        ProGpuWindowBackendKind effectiveWindowBackend =
            ProGpuWindowingRegistry.ResolveRequestedBackend(_windowingBackend);

        IProGpuWindowingPlatform? platform = _windowingPlatform;
        if (platform is null &&
            effectiveWindowBackend != ProGpuWindowBackendKind.Auto &&
            effectiveWindowBackend != ProGpuWindowBackendKind.SilkNet)
        {
            ProGpuWindowingRegistry.TryResolve(out platform, effectiveWindowBackend, requireAvailable: true);
        }

        if (platform is null || platform.BackendKind == ProGpuWindowBackendKind.SilkNet)
        {
            return null;
        }

        ProGpuRenderBackendKind effectiveRenderBackend =
            ProGpuRenderingRegistry.ResolveRequestedBackend(_renderingBackend);
        IProGpuRenderBackend? renderBackend = _renderBackend;
        if (renderBackend is null &&
            (effectiveRenderBackend != ProGpuRenderBackendKind.Auto ||
             platform.BackendKind == ProGpuWindowBackendKind.FerroUI))
        {
            ProGpuRenderingRegistry.TryResolve(out renderBackend, effectiveRenderBackend, requireAvailable: true);
        }

        return new PluggableWindowHost(
            platform,
            effectiveWindowBackend,
            renderBackend,
            effectiveRenderBackend,
            _surfaceGpuContextFactory);
    }

    public void Run(string[]? args = null)
    {
        if (WindowHostServices.Current is null && TryCreatePluggableWindowHost() is { } pluggableHost)
        {
            IWindowHost? previousHost = WindowHostServices.Current;
            WindowHostServices.Current = pluggableHost;
            try
            {
                RunAsync(args).GetAwaiter().GetResult();
                return;
            }
            finally
            {
                if (ReferenceEquals(WindowHostServices.Current, pluggableHost))
                {
                    WindowHostServices.Current = previousHost;
                }
                pluggableHost.Dispose();
            }
        }

        global::System.Globalization.CultureInfo.DefaultThreadCurrentCulture = global::System.Globalization.CultureInfo.InvariantCulture;
        global::System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = global::System.Globalization.CultureInfo.InvariantCulture;
        global::System.Threading.Thread.CurrentThread.CurrentCulture = global::System.Globalization.CultureInfo.InvariantCulture;
        global::System.Threading.Thread.CurrentThread.CurrentUICulture = global::System.Globalization.CultureInfo.InvariantCulture;

        WindowsDpiAwareness.TryEnablePerMonitorV2();

        // Set static dispatcher delegate for asynchronous work
        Microsoft.UI.Xaml.Input.InputSystem.DispatcherQueue = UIThread.Post;
        HotReloadManager.Initialize("Desktop");

        var previousFactory = Window.GpuContextFactory;
        Window.GpuContextFactory = _gpuContextFactory;
        try
        {
            // Launch the App
            var app = new TApp();
            Application.Current = app;
            app.Launch(
                new LaunchActivatedEventArgs(
                    args ?? Array.Empty<string>()));

            // Loop and run while windows are active
            while (WindowManager.ActiveWindows.Count > 0)
            {
                var activeWindows = WindowManager.ActiveWindows;
                var allWindowsUseVSync = true;
                var presentedAnyFrame = false;
                foreach (var activeWindow in activeWindows)
                {
                    if (activeWindow.SilkWindow != null)
                    {
                        allWindowsUseVSync &=
                            activeWindow.SilkWindow.VSync;
                        if (!activeWindow.SilkWindow.IsInitialized)
                        {
                            activeWindow.SilkWindow.Initialize();
                        }
                        activeWindow.SilkWindow.DoEvents();
                        if (activeWindow.SilkWindow != null)
                        {
                            activeWindow.SilkWindow.DoUpdate();
                        }
                        if (activeWindow.SilkWindow != null)
                        {
                            activeWindow.SilkWindow.DoRender();
                            presentedAnyFrame |=
                                activeWindow.PresentedScheduledFrame;
                        }
                    }
                }

                // A synchronized present blocks the active loop. When every retained scene
                // is unchanged there is no present to provide that backpressure, so yield
                // one millisecond instead of spinning on dispatcher/layout checks.
                if (!presentedAnyFrame)
                {
                    global::System.Threading.Thread.Sleep(1);
                }
                else if (allWindowsUseVSync)
                {
                    global::System.Threading.Thread.Yield();
                }
            }
        }
        finally
        {
            Window.GpuContextFactory = previousFactory;
        }
    }

    public async Task RunAsync(string[]? args = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PluggableWindowHost? ownedHost = null;
        IWindowHost? previousHost = WindowHostServices.Current;
        if (WindowHostServices.Current is null)
        {
            ownedHost = TryCreatePluggableWindowHost();
            if (ownedHost is not null)
            {
                WindowHostServices.Current = ownedHost;
            }
        }

        try
        {
            if (WindowHostServices.Current is { } host)
            {
                global::System.Globalization.CultureInfo.DefaultThreadCurrentCulture = global::System.Globalization.CultureInfo.InvariantCulture;
                global::System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = global::System.Globalization.CultureInfo.InvariantCulture;
                global::System.Threading.Thread.CurrentThread.CurrentCulture = global::System.Globalization.CultureInfo.InvariantCulture;
                global::System.Threading.Thread.CurrentThread.CurrentUICulture = global::System.Globalization.CultureInfo.InvariantCulture;
                Microsoft.UI.Xaml.Input.InputSystem.DispatcherQueue = UIThread.Post;
                HotReloadManager.Initialize(WindowHostServices.Current.GetType().Name);

                var app = new TApp();
                Application.Current = app;
                app.Launch(new LaunchActivatedEventArgs(args ?? Array.Empty<string>()));
                await host.RunAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            Run(args);
        }
        finally
        {
            if (ownedHost is not null)
            {
                if (ReferenceEquals(WindowHostServices.Current, ownedHost))
                {
                    WindowHostServices.Current = previousHost;
                }
                ownedHost.Dispose();
            }
        }
    }
}
