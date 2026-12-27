using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Color = Silk.NET.WebGPU.Color;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private GpuTexture? _retainedPresentationTexture;
    private GpuTexture? _retainedScrollScratchTexture;
    private bool _retainedPresentationValid;
    private uint _retainedPresentationLogicalWidth;
    private uint _retainedPresentationLogicalHeight;
    private uint _retainedPresentationPixelWidth;
    private uint _retainedPresentationPixelHeight;
    private float _retainedPresentationDpiScale;
    private Vector4 _retainedPresentationClearColor;
    private RenderTargetViewport _retainedPresentationViewport;
    private bool _retainPrimaryMsaaTarget;
    private bool _suppressPrimaryMsaaResolve;
    private bool _retainedMsaaValid;
    private bool _clearDamageRegionOnPreserveTarget;
    private bool _hasRenderCullRect;
    private Rect _renderCullRect;
    private readonly Rect[] _activeMultiDamageRects = new Rect[4];
    private int _activeMultiDamageRectCount;
    private readonly SolidColorBrush _damageClearBrush = new(Vector4.Zero);

    /// <summary>
    /// Invalidates the persistent retained-presentation target so the next
    /// <see cref="RenderSceneRetained"/> call performs a complete full-surface redraw.
    /// </summary>
    public void InvalidateRetainedPresentationTarget()
    {
        _retainedPresentationValid = false;
        _retainedMsaaValid = false;
    }

    /// <summary>
    /// Renders <paramref name="root"/> using a persistent compositor-owned backing
    /// surface so rotating swapchain textures can use <see cref="DamageRect"/> and
    /// <see cref="PreserveTarget"/> for partial redraws without losing unchanged
    /// regions. Single-sample targets maintain a persistent backing texture and blit
    /// to <paramref name="targetView"/>; MSAA targets preserve the persistent MSAA
    /// attachment and resolve directly into <paramref name="targetView"/>.
    /// </summary>
    public void RenderSceneRetained(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        float dpiScale,
        TextureView* targetView,
        Rect? damageRect,
        bool forceFullRedraw = false)
    {
        RenderSceneRetained(
            root,
            logicalWidth,
            logicalHeight,
            renderTargetWidth,
            renderTargetHeight,
            RenderTargetViewport.Full(
                Math.Max(1u, renderTargetWidth),
                Math.Max(1u, renderTargetHeight)),
            dpiScale,
            targetView,
            damageRect,
            forceFullRedraw);
    }

    /// <summary>
    /// Renders <paramref name="root"/> into an explicit viewport using persistent
    /// partial-damage preservation across rotating swapchain buffers.
    /// </summary>
    public void RenderSceneRetained(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        RenderTargetViewport viewport,
        float dpiScale,
        TextureView* targetView,
        Rect? damageRect,
        bool forceFullRedraw = false)
    {
        if (_isDisposed) return;

        logicalWidth = Math.Max(1u, logicalWidth);
        logicalHeight = Math.Max(1u, logicalHeight);
        renderTargetWidth = Math.Max(1u, renderTargetWidth);
        renderTargetHeight = Math.Max(1u, renderTargetHeight);
        float safeDpi = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;
        RenderTargetViewport normalizedViewport = NormalizeRenderTargetViewport(
            viewport,
            renderTargetWidth,
            renderTargetHeight);

        bool targetConfigMatches =
            _retainedPresentationLogicalWidth == logicalWidth &&
            _retainedPresentationLogicalHeight == logicalHeight &&
            _retainedPresentationPixelWidth == renderTargetWidth &&
            _retainedPresentationPixelHeight == renderTargetHeight &&
            _retainedPresentationDpiScale == safeDpi &&
            _retainedPresentationClearColor == ClearColor &&
            _retainedPresentationViewport == normalizedViewport;

        // Normalize and clamp optional damage rectangle to the logical canvas.
        Rect? effectiveDamage = null;
        bool isPartialDamage = false;
        if (!forceFullRedraw &&
            targetConfigMatches &&
            damageRect is { } rawDamage &&
            IsFiniteRect(rawDamage))
        {
            // Expand by 1 logical pixel on each side so antialiased edges on
            // the damage boundary are cleanly recomposited.
            float x0 = MathF.Max(0f, MathF.Floor(rawDamage.X - 1f));
            float y0 = MathF.Max(0f, MathF.Floor(rawDamage.Y - 1f));
            float x1 = MathF.Min(logicalWidth, MathF.Ceiling(rawDamage.X + rawDamage.Width + 1f));
            float y1 = MathF.Min(logicalHeight, MathF.Ceiling(rawDamage.Y + rawDamage.Height + 1f));
            if (x1 > x0 && y1 > y0)
            {
                float dmgArea = (x1 - x0) * (y1 - y0);
                float fullArea = (float)logicalWidth * logicalHeight;
                // Only use partial-damage path when it actually covers a strict subset
                // (<= 85% of the surface); otherwise a full clear-and-draw is faster.
                if (dmgArea < fullArea * 0.85f)
                {
                    effectiveDamage = new Rect(x0, y0, x1 - x0, y1 - y0);
                    isPartialDamage = true;
                }
            }
        }

        if (Options.PrimarySampleCount > 1 && VectorEngine != VectorRenderingEngine.Wavefront)
        {
            RenderSceneRetainedMsaa(
                root,
                logicalWidth,
                logicalHeight,
                renderTargetWidth,
                renderTargetHeight,
                normalizedViewport,
                safeDpi,
                targetView,
                effectiveDamage,
                isPartialDamage && _retainedMsaaValid && _msaaTexture != null);
            return;
        }

        RenderSceneRetainedSingleSample(
            root,
            logicalWidth,
            logicalHeight,
            renderTargetWidth,
            renderTargetHeight,
            normalizedViewport,
            safeDpi,
            targetView,
            effectiveDamage,
            isPartialDamage && _retainedPresentationValid && _retainedPresentationTexture != null);
    }

    /// <summary>
    /// Renders <paramref name="root"/> using up to four disjoint logical damage rectangles
    /// into the persistent backing surface with a single final resolve or blit into
    /// <paramref name="targetView"/>. Disjoint rects avoid inflating sparse updates (such as
    /// a top-bar clock plus a distant cursor) into a full-screen bounding union.
    /// </summary>
    public void RenderSceneRetained(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        RenderTargetViewport viewport,
        float dpiScale,
        TextureView* targetView,
        ReadOnlySpan<Rect> damageRects,
        bool forceFullRedraw = false)
    {
        if (_isDisposed) return;

        if (forceFullRedraw || damageRects.Length <= 1)
        {
            RenderSceneRetained(
                root,
                logicalWidth,
                logicalHeight,
                renderTargetWidth,
                renderTargetHeight,
                viewport,
                dpiScale,
                targetView,
                damageRects.Length == 1 ? damageRects[0] : (Rect?)null,
                forceFullRedraw);
            return;
        }

        logicalWidth = Math.Max(1u, logicalWidth);
        logicalHeight = Math.Max(1u, logicalHeight);
        renderTargetWidth = Math.Max(1u, renderTargetWidth);
        renderTargetHeight = Math.Max(1u, renderTargetHeight);
        float safeDpi = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;
        RenderTargetViewport normalizedViewport = NormalizeRenderTargetViewport(
            viewport,
            renderTargetWidth,
            renderTargetHeight);

        bool targetConfigMatches =
            _retainedPresentationLogicalWidth == logicalWidth &&
            _retainedPresentationLogicalHeight == logicalHeight &&
            _retainedPresentationPixelWidth == renderTargetWidth &&
            _retainedPresentationPixelHeight == renderTargetHeight &&
            _retainedPresentationDpiScale == safeDpi &&
            _retainedPresentationClearColor == ClearColor &&
            _retainedPresentationViewport == normalizedViewport;

        bool canUseMsaa = Options.PrimarySampleCount > 1 && VectorEngine != VectorRenderingEngine.Wavefront;
        bool backingReady = canUseMsaa
            ? (_retainedMsaaValid && _msaaTexture != null)
            : (_retainedPresentationValid && _retainedPresentationTexture != null &&
               !_retainedPresentationTexture.IsDisposed &&
               _retainedPresentationTexture.Width == Math.Max(1u, RoundNonNegativeToUInt(normalizedViewport.Width)) &&
               _retainedPresentationTexture.Height == Math.Max(1u, RoundNonNegativeToUInt(normalizedViewport.Height)) &&
               _retainedPresentationTexture.Format == RenderFormat);

        if (!targetConfigMatches || !backingReady)
        {
            RenderSceneRetained(
                root,
                logicalWidth,
                logicalHeight,
                renderTargetWidth,
                renderTargetHeight,
                normalizedViewport,
                safeDpi,
                targetView,
                (Rect?)null,
                forceFullRedraw: true);
            return;
        }

        // Clamp, expand by 1 logical px for AA, and merge any overlapping rects
        // into up to 4 strictly disjoint rects.
        Span<Rect> merged = stackalloc Rect[4];
        int mergedCount = 0;
        for (int i = 0; i < damageRects.Length; i++)
        {
            Rect raw = damageRects[i];
            if (!IsFiniteRect(raw))
            {
                mergedCount = 0;
                break;
            }
            float x0 = MathF.Max(0f, MathF.Floor(raw.X - 1f));
            float y0 = MathF.Max(0f, MathF.Floor(raw.Y - 1f));
            float x1 = MathF.Min(logicalWidth, MathF.Ceiling(raw.X + raw.Width + 1f));
            float y1 = MathF.Min(logicalHeight, MathF.Ceiling(raw.Y + raw.Height + 1f));
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }
            Rect clamped = new(x0, y0, x1 - x0, y1 - y0);
            bool mergedIntoExisting = false;
            for (int j = 0; j < mergedCount; j++)
            {
                if (RectsIntersect(merged[j], clamped))
                {
                    float ux0 = MathF.Min(merged[j].X, clamped.X);
                    float uy0 = MathF.Min(merged[j].Y, clamped.Y);
                    float ux1 = MathF.Max(merged[j].X + merged[j].Width, clamped.X + clamped.Width);
                    float uy1 = MathF.Max(merged[j].Y + merged[j].Height, clamped.Y + clamped.Height);
                    merged[j] = new Rect(ux0, uy0, ux1 - ux0, uy1 - uy0);
                    mergedIntoExisting = true;
                    break;
                }
            }
            if (!mergedIntoExisting)
            {
                if (mergedCount < merged.Length)
                {
                    merged[mergedCount++] = clamped;
                }
                else
                {
                    // Merge into last slot if > 4 disjoint rects.
                    int last = mergedCount - 1;
                    float ux0 = MathF.Min(merged[last].X, clamped.X);
                    float uy0 = MathF.Min(merged[last].Y, clamped.Y);
                    float ux1 = MathF.Max(merged[last].X + merged[last].Width, clamped.X + clamped.Width);
                    float uy1 = MathF.Max(merged[last].Y + merged[last].Height, clamped.Y + clamped.Height);
                    merged[last] = new Rect(ux0, uy0, ux1 - ux0, uy1 - uy0);
                }
            }
        }

        // Collapse any transitive overlaps introduced by merging.
        for (int a = 0; a < mergedCount; a++)
        {
            for (int b = a + 1; b < mergedCount; b++)
            {
                if (RectsIntersect(merged[a], merged[b]))
                {
                    float ux0 = MathF.Min(merged[a].X, merged[b].X);
                    float uy0 = MathF.Min(merged[a].Y, merged[b].Y);
                    float ux1 = MathF.Max(merged[a].X + merged[a].Width, merged[b].X + merged[b].Width);
                    float uy1 = MathF.Max(merged[a].Y + merged[a].Height, merged[b].Y + merged[b].Height);
                    merged[a] = new Rect(ux0, uy0, ux1 - ux0, uy1 - uy0);
                    merged[b] = merged[mergedCount - 1];
                    mergedCount--;
                    b = a;
                }
            }
        }

        float totalArea = 0f;
        for (int i = 0; i < mergedCount; i++)
        {
            totalArea += merged[i].Width * merged[i].Height;
        }
        float fullArea = (float)logicalWidth * logicalHeight;
        if (mergedCount == 0 || totalArea >= fullArea * 0.75f)
        {
            RenderSceneRetained(
                root,
                logicalWidth,
                logicalHeight,
                renderTargetWidth,
                renderTargetHeight,
                normalizedViewport,
                safeDpi,
                targetView,
                (Rect?)null,
                forceFullRedraw: true);
            return;
        }

        bool prevPreserve = PreserveTarget;
        Rect? prevDamage = DamageRect;
        bool prevRetainMsaa = _retainPrimaryMsaaTarget;
        bool prevSuppressResolve = _suppressPrimaryMsaaResolve;
        bool prevClearDamage = _clearDamageRegionOnPreserveTarget;
        int prevMultiDamageCount = _activeMultiDamageRectCount;
        try
        {
            for (int i = 0; i < mergedCount; i++)
            {
                _activeMultiDamageRects[i] = merged[i];
            }
            _activeMultiDamageRectCount = mergedCount;
            PreserveTarget = true;
            DamageRect = null;
            _clearDamageRegionOnPreserveTarget = true;
            _suppressPrimaryMsaaResolve = false;

            if (canUseMsaa)
            {
                _retainPrimaryMsaaTarget = true;
                // Single-pass multi-rect damage: one CPU compilation pass, one GPU upload,
                // one CommandEncoder, one RenderPass with per-rect scissors, one resolve & submit.
                RenderScene(
                    root,
                    logicalWidth,
                    logicalHeight,
                    renderTargetWidth,
                    renderTargetHeight,
                    normalizedViewport,
                    safeDpi,
                    targetView);
                _retainedMsaaValid = _msaaTexture != null;
            }
            else
            {
                uint backingWidth = _retainedPresentationTexture!.Width;
                uint backingHeight = _retainedPresentationTexture.Height;
                RenderScene(
                    root,
                    logicalWidth,
                    logicalHeight,
                    backingWidth,
                    backingHeight,
                    RenderTargetViewport.Full(backingWidth, backingHeight),
                    safeDpi,
                    _retainedPresentationTexture.ViewPtr);
                _retainedPresentationValid = true;
                Vector4 clear = ClearColor;
                GpuTextureBlitter.Blit(
                    _retainedPresentationTexture,
                    targetView,
                    RenderFormat,
                    new GpuTextureBlitViewport(
                        normalizedViewport.X,
                        normalizedViewport.Y,
                        normalizedViewport.Width,
                        normalizedViewport.Height),
                    new Color
                    {
                        R = clear.X,
                        G = clear.Y,
                        B = clear.Z,
                        A = clear.W
                    });
            }
        }
        catch
        {
            _retainedMsaaValid = false;
            _retainedPresentationValid = false;
            throw;
        }
        finally
        {
            PreserveTarget = prevPreserve;
            DamageRect = prevDamage;
            _retainPrimaryMsaaTarget = prevRetainMsaa;
            _suppressPrimaryMsaaResolve = prevSuppressResolve;
            _clearDamageRegionOnPreserveTarget = prevClearDamage;
            _activeMultiDamageRectCount = prevMultiDamageCount;
        }
    }

    private void RenderSceneRetainedMsaa(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        RenderTargetViewport viewport,
        float dpiScale,
        TextureView* targetView,
        Rect? damageRect,
        bool canPreserve)
    {
        bool prevPreserve = PreserveTarget;
        Rect? prevDamage = DamageRect;
        bool prevRetainMsaa = _retainPrimaryMsaaTarget;
        bool prevClearDamage = _clearDamageRegionOnPreserveTarget;
        try
        {
            _retainPrimaryMsaaTarget = true;
            PreserveTarget = canPreserve && damageRect.HasValue;
            DamageRect = canPreserve ? damageRect : null;
            _clearDamageRegionOnPreserveTarget = PreserveTarget && DamageRect.HasValue;

            RenderScene(
                root,
                logicalWidth,
                logicalHeight,
                renderTargetWidth,
                renderTargetHeight,
                viewport,
                dpiScale,
                targetView);

            _retainedPresentationLogicalWidth = logicalWidth;
            _retainedPresentationLogicalHeight = logicalHeight;
            _retainedPresentationPixelWidth = renderTargetWidth;
            _retainedPresentationPixelHeight = renderTargetHeight;
            _retainedPresentationDpiScale = dpiScale;
            _retainedPresentationClearColor = ClearColor;
            _retainedPresentationViewport = viewport;
            _retainedMsaaValid = _msaaTexture != null;
        }
        catch
        {
            _retainedMsaaValid = false;
            throw;
        }
        finally
        {
            PreserveTarget = prevPreserve;
            DamageRect = prevDamage;
            _retainPrimaryMsaaTarget = prevRetainMsaa;
            _clearDamageRegionOnPreserveTarget = prevClearDamage;
        }
    }

    private void RenderSceneRetainedSingleSample(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        RenderTargetViewport viewport,
        float dpiScale,
        TextureView* targetView,
        Rect? damageRect,
        bool canPreserve)
    {
        uint backingWidth = Math.Max(1u, RoundNonNegativeToUInt(viewport.Width));
        uint backingHeight = Math.Max(1u, RoundNonNegativeToUInt(viewport.Height));
        if (_retainedPresentationTexture is null ||
            _retainedPresentationTexture.IsDisposed ||
            _retainedPresentationTexture.Width != backingWidth ||
            _retainedPresentationTexture.Height != backingHeight ||
            _retainedPresentationTexture.Format != RenderFormat)
        {
            _retainedPresentationTexture?.Dispose();
            _retainedPresentationTexture = new GpuTexture(
                _context,
                backingWidth,
                backingHeight,
                RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc | TextureUsage.CopyDst,
                "Retained Presentation Backing",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            _retainedPresentationValid = false;
            canPreserve = false;
        }

        bool prevPreserve = PreserveTarget;
        Rect? prevDamage = DamageRect;
        bool prevClearDamage = _clearDamageRegionOnPreserveTarget;
        try
        {
            PreserveTarget = canPreserve && damageRect.HasValue;
            DamageRect = canPreserve ? damageRect : null;
            _clearDamageRegionOnPreserveTarget = PreserveTarget && DamageRect.HasValue;

            RenderScene(
                root,
                logicalWidth,
                logicalHeight,
                backingWidth,
                backingHeight,
                RenderTargetViewport.Full(backingWidth, backingHeight),
                dpiScale,
                _retainedPresentationTexture.ViewPtr);

            _retainedPresentationLogicalWidth = logicalWidth;
            _retainedPresentationLogicalHeight = logicalHeight;
            _retainedPresentationPixelWidth = renderTargetWidth;
            _retainedPresentationPixelHeight = renderTargetHeight;
            _retainedPresentationDpiScale = dpiScale;
            _retainedPresentationClearColor = ClearColor;
            _retainedPresentationViewport = viewport;
            _retainedPresentationValid = true;
        }
        catch
        {
            _retainedPresentationValid = false;
            throw;
        }
        finally
        {
            PreserveTarget = prevPreserve;
            DamageRect = prevDamage;
            _clearDamageRegionOnPreserveTarget = prevClearDamage;
        }

        Vector4 clear = ClearColor;
        GpuTextureBlitter.Blit(
            _retainedPresentationTexture,
            targetView,
            RenderFormat,
            new GpuTextureBlitViewport(
                viewport.X,
                viewport.Y,
                viewport.Width,
                viewport.Height),
            new Color
            {
                R = clear.X,
                G = clear.Y,
                B = clear.Z,
                A = clear.W
            });
    }

    private void EmitPreserveTargetDamageClearQuad(Rect damage)
    {
        if (!_clearDamageRegionOnPreserveTarget ||
            damage.Width <= 0f ||
            damage.Height <= 0f)
        {
            return;
        }

        CommitPendingDrawCalls();
        GpuBlendMode savedBlend = _activeBlendMode;
        bool savedSuspendHitTest = _suspendHitTestCacheWrites;
        try
        {
            _activeBlendMode = GpuBlendMode.Src;
            _suspendHitTestCacheWrites = true;

            Vector4 c = ClearColor;
            _damageClearBrush.Color = c;
            // Expand the clear quad slightly beyond the damage rect so SDF edge AA
            // never attenuates coverage inside the exact hardware damage scissor.
            var clearCmd = new RenderCommand
            {
                Type = RenderCommandType.DrawRect,
                Rect = new Rect(damage.X - 2f, damage.Y - 2f, damage.Width + 4f, damage.Height + 4f),
                Brush = _damageClearBrush
            };
            CompileRectCommand(clearCmd, Matrix4x4.Identity);
            CommitPendingDrawCalls();
        }
        finally
        {
            _activeBlendMode = savedBlend;
            _suspendHitTestCacheWrites = savedSuspendHitTest;
        }
    }

    /// <summary>
    /// Shifts the surviving pixels of a scrolled logical region inside the
    /// persistent single-sample backing surface on the GPU (FerroUI whole-pixel
    /// scroll blit) and outputs up to two newly exposed logical strips to pass
    /// to <see cref="RenderSceneRetained(Visual,uint,uint,uint,uint,RenderTargetViewport,float,TextureView*,ReadOnlySpan{Rect},bool)"/>.
    /// </summary>
    public bool TryBlitRetainedScrollRegion(
        Rect logicalRegion,
        int deltaPixelX,
        int deltaPixelY,
        out Rect exposedStrip1,
        out Rect exposedStrip2)
    {
        exposedStrip1 = default;
        exposedStrip2 = default;

        if (_isDisposed ||
            !_retainedPresentationValid ||
            _retainedPresentationTexture is null ||
            _retainedPresentationTexture.IsDisposed ||
            (deltaPixelX == 0 && deltaPixelY == 0) ||
            !IsFiniteRect(logicalRegion))
        {
            return false;
        }

        float dpi = _retainedPresentationDpiScale > 0f ? _retainedPresentationDpiScale : 1f;
        uint texW = _retainedPresentationTexture.Width;
        uint texH = _retainedPresentationTexture.Height;

        int rx0 = Math.Clamp((int)MathF.Ceiling(logicalRegion.X * dpi), 0, (int)texW);
        int ry0 = Math.Clamp((int)MathF.Ceiling(logicalRegion.Y * dpi), 0, (int)texH);
        int rx1 = Math.Clamp((int)MathF.Floor((logicalRegion.X + logicalRegion.Width) * dpi), 0, (int)texW);
        int ry1 = Math.Clamp((int)MathF.Floor((logicalRegion.Y + logicalRegion.Height) * dpi), 0, (int)texH);
        int rw = rx1 - rx0;
        int rh = ry1 - ry0;
        // FerroUI Moves heuristic: only scroll-blit regions >= 128x128 physical px.
        if (rw < 128 || rh < 128)
        {
            return false;
        }

        int copyW = rw - Math.Abs(deltaPixelX);
        int copyH = rh - Math.Abs(deltaPixelY);
        if (copyW <= 0 || copyH <= 0 || (long)copyW * copyH * 2L < (long)rw * rh)
        {
            // Kept overlap < 50% of region -> ordinary redraw is cheaper.
            return false;
        }

        int srcX = deltaPixelX >= 0 ? rx0 : rx0 - deltaPixelX;
        int srcY = deltaPixelY >= 0 ? ry0 : ry0 - deltaPixelY;
        int dstX = deltaPixelX >= 0 ? rx0 + deltaPixelX : rx0;
        int dstY = deltaPixelY >= 0 ? ry0 + deltaPixelY : ry0;

        if (_retainedScrollScratchTexture is null ||
            _retainedScrollScratchTexture.IsDisposed ||
            _retainedScrollScratchTexture.Width < (uint)copyW ||
            _retainedScrollScratchTexture.Height < (uint)copyH ||
            _retainedScrollScratchTexture.Format != RenderFormat)
        {
            _retainedScrollScratchTexture?.Dispose();
            uint sw = Math.Max((uint)copyW, texW);
            uint sh = Math.Max((uint)copyH, texH);
            _retainedScrollScratchTexture = new GpuTexture(
                _context,
                sw,
                sh,
                RenderFormat,
                TextureUsage.CopySrc | TextureUsage.CopyDst,
                "Retained Scroll Scratch",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
        }

        lock (_context.RenderLock)
        {
            var encDesc = new CommandEncoderDescriptor();
            var encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            var copyExtent = new Extent3D
            {
                Width = (uint)copyW,
                Height = (uint)copyH,
                DepthOrArrayLayers = 1u
            };
            var srcTex = new ImageCopyTexture
            {
                Texture = _retainedPresentationTexture.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = (uint)srcX, Y = (uint)srcY, Z = 0u },
                Aspect = TextureAspect.All
            };
            var scratchTex = new ImageCopyTexture
            {
                Texture = _retainedScrollScratchTexture.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = 0u, Y = 0u, Z = 0u },
                Aspect = TextureAspect.All
            };
            var dstTex = new ImageCopyTexture
            {
                Texture = _retainedPresentationTexture.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = (uint)dstX, Y = (uint)dstY, Z = 0u },
                Aspect = TextureAspect.All
            };

            _context.Api.CommandEncoderCopyTextureToTexture(encoder, &srcTex, &scratchTex, &copyExtent);
            _context.Api.CommandEncoderCopyTextureToTexture(encoder, &scratchTex, &dstTex, &copyExtent);

            var cbDesc = new CommandBufferDescriptor();
            var cb = _context.Api.CommandEncoderFinish(encoder, &cbDesc);
            _context.Submit(1, &cb);
            _context.Api.CommandBufferRelease(cb);
            _context.Api.CommandEncoderRelease(encoder);
        }

        // Compute exposed logical strips to repaint.
        float invDpi = 1f / dpi;
        if (deltaPixelY != 0)
        {
            int sy0 = deltaPixelY > 0 ? ry0 : ry1 + deltaPixelY;
            int sh = Math.Abs(deltaPixelY);
            exposedStrip1 = new Rect(rx0 * invDpi, sy0 * invDpi, rw * invDpi, sh * invDpi);
        }
        if (deltaPixelX != 0)
        {
            int sx0 = deltaPixelX > 0 ? rx0 : rx1 + deltaPixelX;
            int sw = Math.Abs(deltaPixelX);
            Rect horizStrip = new(sx0 * invDpi, ry0 * invDpi, sw * invDpi, rh * invDpi);
            if (exposedStrip1.Width <= 0f || exposedStrip1.Height <= 0f)
            {
                exposedStrip1 = horizStrip;
            }
            else
            {
                exposedStrip2 = horizStrip;
            }
        }
        return true;
    }

    private void DisposeRetainedPresentationResources()
    {
        _retainedScrollScratchTexture?.Dispose();
        _retainedScrollScratchTexture = null;
        _retainedPresentationTexture?.Dispose();
        _retainedPresentationTexture = null;
        _retainedPresentationValid = false;
        _retainedMsaaValid = false;
    }

    private ulong GetRetainedPresentationTextureBytes()
    {
        return GetTextureBytes(_retainedPresentationTexture);
    }

    private static bool RectsIntersect(in Rect a, in Rect b)
    {
        return a.Width > 0f &&
            a.Height > 0f &&
            b.Width > 0f &&
            b.Height > 0f &&
            a.X < b.X + b.Width &&
            b.X < a.X + a.Width &&
            a.Y < b.Y + b.Height &&
            b.Y < a.Y + a.Height;
    }

    private static Rect IntersectRect(in Rect a, in Rect b)
    {
        float x1 = MathF.Max(a.X, b.X);
        float y1 = MathF.Max(a.Y, b.Y);
        float x2 = MathF.Min(a.X + a.Width, b.X + b.Width);
        float y2 = MathF.Min(a.Y + a.Height, b.Y + b.Height);
        return new Rect(x1, y1, MathF.Max(0f, x2 - x1), MathF.Max(0f, y2 - y1));
    }

    private bool IsLocalRectIntersectingCullRect(in Rect localRect, in Matrix4x4 transform)
    {
        if (!_hasRenderCullRect || !IsFiniteAffine2D(transform) || !IsFiniteRect(localRect))
        {
            return true;
        }

        Vector2 p0 = Vector2.Transform(new Vector2(localRect.X, localRect.Y), transform);
        Vector2 p1 = Vector2.Transform(new Vector2(localRect.X + localRect.Width, localRect.Y), transform);
        Vector2 p2 = Vector2.Transform(new Vector2(localRect.X, localRect.Y + localRect.Height), transform);
        Vector2 p3 = Vector2.Transform(new Vector2(localRect.X + localRect.Width, localRect.Y + localRect.Height), transform);
        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

        Rect cull = _renderCullRect;
        return maxX > cull.X && minX < cull.X + cull.Width &&
            maxY > cull.Y && minY < cull.Y + cull.Height;
    }
}
