using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;
using ProGPU.Rendering.FerroUI;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;
using Xunit;

namespace ProGPU.FerroUI.Tests;

public sealed unsafe class SceneRingAndEventRingTests
{
    [Fact]
    public void AbiStructs_MatchExactCAbiByteSizes()
    {
        Assert.Equal(16, sizeof(FerroHostEventRingHeader));
        Assert.Equal(96, sizeof(FerroHostEventRecord));
        Assert.Equal(16, sizeof(FerroHostSceneRingHeader));
        Assert.Equal(40, sizeof(FerroHostWindowMetrics));
        Assert.Equal(32, sizeof(FerroHostRawHandles));
        Assert.Equal(48, sizeof(FerroHostScreenInfo));
        Assert.Equal(16, sizeof(FerroHostRendererConfig));
        Assert.Equal(16, sizeof(FerroHostCompositorConfig));
        Assert.Equal(32, sizeof(FerroHostFrameStats));
        Assert.Equal(24, sizeof(FerroHostHitResult));
        Assert.Equal(16, sizeof(FerroHostRectF));
        Assert.Equal(24, sizeof(FerroHostTextMetrics));
        Assert.Equal(8, sizeof(FerroHostGradientStop));
        Assert.Equal(8, sizeof(ProGpuGradientStop));
        Assert.Equal(8, sizeof(FerroHostChildOrder));
        Assert.Equal(120, sizeof(FerroHostUiQuad));
        Assert.Equal(120, sizeof(ProGpuUiQuad));
        Assert.Equal(96, sizeof(FerroHostExternalTextureDesc));
        Assert.Equal(8 + 80 * sizeof(nint), sizeof(FerroHostApi));
    }

    [Fact]
    public void FerroSceneEncoder_EncodesValidFhs1RingWithRetainedTreeAnd2DOps()
    {
        using var encoder = new FerroSceneEncoder(initialCapacity: 512);

        encoder.SetClearColor(ProGpuRgbaColor.FromRgba(16, 32, 48, 255));
        encoder.CreateVisual(1u, ProGpuVisualKind.Container);
        encoder.CreateVisual(2u, ProGpuVisualKind.DrawList);
        encoder.SetRoot(1u);
        encoder.AddChild(1u, 2u, zIndex: 5);
        encoder.SetBounds(2u, 10f, 20f, 200f, 100f);
        encoder.SetTransform(2u, 1f, 0f, 0f, 1f, 4f, 8f);
        encoder.SetOpacity(2u, 0.85f);
        encoder.SetVisible(2u, true);
        encoder.SetClipRect(2u, 0f, 0f, 200f, 100f, 6f, 6f);
        encoder.SetTag(2u, 0xCAFEBABE_12345678UL);
        encoder.SetHitTestVisible(2u, true);
        encoder.SetBlurEffect(2u, 2.5f);
        encoder.SetDropShadow(2u, 2f, 4f, 8f, ProGpuRgbaColor.FromRgba(0, 0, 0, 128));

        encoder.BeginDrawList(2u);
        encoder.DrawClear(ProGpuRgbaColor.Transparent);
        encoder.DrawRect(0f, 0f, 100f, 50f, 4f, 4f, ProGpuRgbaColor.FromRgba(255, 0, 0, 255), ProGpuRgbaColor.White, 2f);
        encoder.DrawEllipse(50f, 25f, 20f, 15f, ProGpuRgbaColor.FromRgba(0, 255, 0, 255));
        encoder.DrawLine(0f, 0f, 100f, 50f, ProGpuRgbaColor.FromRgba(0, 0, 255, 255), 1.5f, ProGpuLineCap.Round);
        encoder.DrawText(8f, 20f, "Hello Zażółć 🚀", 16f, ProGpuRgbaColor.White, 180f, "Inter", 600u, 0u);
        ReadOnlySpan<ProGpuGradientStop> stops = [
            new ProGpuGradientStop(0f, ProGpuRgbaColor.FromRgba(255, 0, 0, 255)),
            new ProGpuGradientStop(1f, ProGpuRgbaColor.FromRgba(0, 0, 255, 255)),
        ];
        encoder.DrawLinearGradientRect(4f, 4f, 80f, 40f, 2f, 2f, 0f, 0f, 80f, 0f, stops);
        ReadOnlySpan<ProGpuUiQuad> quads = [
            ProGpuUiQuad.CreateSolidRect(0f, 0f, 32f, 32f, 1f, 0.5f, 0.25f, 1f),
        ];
        encoder.DrawUiQuads(quads);
        Span<FerroHostUiQuad> reserved = encoder.NativeWriter.ReserveUiQuads(1);
        reserved[0] = FerroHostUiQuad.CreateSolidRect(4f, 4f, 16f, 16f, 0.2f, 0.8f, 0.4f, 1f);
        ReadOnlySpan<ushort> glyphIds = [10, 20, 30];
        ReadOnlySpan<float> advances = [8f, 8.5f, 9f];
        encoder.DrawPositionedGlyphs(0xBEEFUL, 14f, 10f, 24f, ProGpuRgbaColor.White, glyphIds, advances);
        ReadOnlySpan<float> polyPts = [0f, 0f, 20f, 10f, 40f, 0f];
        encoder.DrawPolyline(polyPts, ProGpuRgbaColor.FromRgba(255, 255, 0, 255), 2f, ProGpuLineCap.Round, ProGpuLineJoin.Bevel, closed: true);
        ReadOnlySpan<ProGpuPathVerb> pathVerbs = [ProGpuPathVerb.MoveTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.Close];
        ReadOnlySpan<float> pathCoords = [0f, 0f, 20f, 0f, 10f, 20f];
        encoder.PushClipPathInline(pathVerbs, pathCoords, ProGpuFillRule.NonZero);
        encoder.DrawPathInline(pathVerbs, pathCoords, fillRgba8: ProGpuRgbaColor.FromRgba(0, 200, 100, 255), strokeRgba8: ProGpuRgbaColor.White, strokeWidth: 1.5f);
        encoder.DrawDisplayList(0x1234UL, 5f, 10f, 0.9f);
        encoder.Pop(1u);
        encoder.PushClipRect(0f, 0f, 50f, 50f);
        encoder.PushTransform(1f, 0f, 0f, 1f, 1f, 2f);
        encoder.PushOpacity(0.5f);
        encoder.PushBlendMode(ProGpuBlendMode.Multiply);
        encoder.Pop(4u);
        encoder.EndDrawList();
        encoder.UpdateVisualBatch(2u, FerroHostVisualUpdateMask.Bounds | FerroHostVisualUpdateMask.Opacity | FerroHostVisualUpdateMask.Tag,
            x: 1f, y: 2f, width: 30f, height: 40f, opacity: 0.75f, userTag: 0xABCDUL);
        ReadOnlySpan<FerroHostChildOrder> children = [new FerroHostChildOrder(2u, 1)];
        encoder.SetChildren(1u, children);
        encoder.SetDisplayList(2u, 0x1234UL);
        encoder.ScrollOffset(2u, 0f, -12f, 0f, 0f, 200f, 100f);
        encoder.CommitAndRender(1.25);

        // Verify AppendRawCommands splicing produces valid aligned FHS1 ring
        using var sub = new FerroSceneWriter(256);
        sub.DrawRect(1f, 2f, 3f, 4f, fillRgba8: FerroHostColor.White);
        sub.DrawText(0f, 12f, "Spliced UTF-8 🚀", 14f, FerroHostColor.Black, family: "Inter");
        encoder.AppendRawCommands(sub.GetCommandBodySpan(), sub.CommandCount);

        ReadOnlySpan<byte> ring = encoder.GetEncodedBytes();
        Assert.Equal(encoder.WrittenBytes, ring.Length);
        Assert.Equal(FerroHostConstants.SceneRingMagic, BinaryPrimitives.ReadUInt32LittleEndian(ring[0..4]));
        Assert.Equal(FerroHostConstants.SceneRingVersion, BinaryPrimitives.ReadUInt32LittleEndian(ring[4..8]));
        Assert.Equal(encoder.CommandCount, BinaryPrimitives.ReadUInt32LittleEndian(ring[8..12]));
        Assert.Equal((uint)ring.Length, BinaryPrimitives.ReadUInt32LittleEndian(ring[12..16]));

        // Walk every command word0 in the ring to verify 4-byte framing integrity from start to end
        int offset = 16;
        uint walked = 0;
        while (offset < ring.Length)
        {
            uint word0 = BinaryPrimitives.ReadUInt32LittleEndian(ring.Slice(offset, 4));
            uint sizeWords = word0 >> 16;
            int cmdBytes = sizeWords > 0
                ? (int)(sizeWords * 4u)
                : (int)BinaryPrimitives.ReadUInt32LittleEndian(ring.Slice(offset + 4, 4));
            Assert.True(cmdBytes >= 4 && (cmdBytes % 4) == 0);
            offset += cmdBytes;
            walked++;
        }

        Assert.Equal(ring.Length, offset);
        Assert.Equal(encoder.CommandCount, walked);

        // Reset keeps pooled buffer ready for next frame
        encoder.Reset();
        Assert.Equal(0u, encoder.CommandCount);
        Assert.Equal(16, encoder.WrittenBytes);
    }

    [Fact]
    public void FerroSceneEncoder_DrawUiQuads_UsesExtended32BitHeaderAbove256KiB()
    {
        using var encoder = new FerroSceneEncoder();
        // 2500 * 120 = 300,000 bytes > 262,140 compact command limit
        var quads = new ProGpuUiQuad[2500];
        for (int i = 0; i < quads.Length; i++)
        {
            quads[i] = ProGpuUiQuad.CreateSolidRect(i, 0f, 10f, 10f, 1f, 0f, 0f, 1f);
        }

        encoder.DrawUiQuads(quads);
        ReadOnlySpan<byte> ring = encoder.GetEncodedBytes();

        Assert.Equal(1u, encoder.CommandCount);
        uint word0 = BinaryPrimitives.ReadUInt32LittleEndian(ring.Slice(16, 4));
        Assert.Equal((byte)FerroHostSceneOp.DrawUiQuads, (byte)(word0 & 0xFFu));
        Assert.Equal(0u, word0 >> 16); // Extended length marker
        uint extTotal = BinaryPrimitives.ReadUInt32LittleEndian(ring.Slice(20, 4));
        Assert.Equal((uint)(8 + 4 + 2500 * 120), extTotal);
        Assert.Equal((int)(16 + extTotal), ring.Length);
    }

    [Fact]
    public void FerroEventReader_AndMapper_DecodeAllEventKindsZeroAlloc()
    {
        var records = new FerroHostEventRecord[]
        {
            new() { Kind = FerroHostEventKind.Resized, Flags = 2u, Window = 10UL, TimestampMs = 100UL, F32_0 = 800f, F32_1 = 600f, I32_0 = 1600, I32_1 = 1200 },
            new() { Kind = FerroHostEventKind.Moved, Window = 10UL, TimestampMs = 101UL, I32_0 = 120, I32_1 = 240 },
            new() { Kind = FerroHostEventKind.ScaleFactorChanged, Window = 10UL, TimestampMs = 102UL, U64_0 = BitConverter.DoubleToUInt64Bits(2.0), F32_0 = 800f, F32_1 = 600f },
            new() { Kind = FerroHostEventKind.Focused, Flags = 1u, Window = 10UL, TimestampMs = 103UL },
            new() { Kind = FerroHostEventKind.CloseRequested, Flags = 3u, Window = 10UL, TimestampMs = 104UL },
            new() { Kind = FerroHostEventKind.RedrawRequested, Window = 10UL, TimestampMs = 105UL, F32_0 = 1f, F32_1 = 2f, F32_2 = 30f, F32_3 = 40f },
            new() { Kind = FerroHostEventKind.WindowStateChanged, Flags = (uint)FerroHostWindowState.Maximized, Window = 10UL, TimestampMs = 106UL, I32_0 = 1 },
            // FerroUI C-ABI wire encoding: KeyModifiers (1=Alt, 2=Control, 4=Shift, 8=Super),
            // Key ordinals (44=A, 6=Enter, 13=Escape), InputDeviceKind (0=Mouse, 1=Keyboard, 2=Touch, 3=Pen).
            new() { Kind = FerroHostEventKind.Key, Flags = 1u | (2u << 4), Window = 10UL, TimestampMs = 107UL, I32_0 = 44, I32_1 = 30, U64_1 = 99UL },
            CreateTextRecord(FerroHostEventKind.TextInput, 10UL, 108UL, "Hi Ł!"),
            new() { Kind = FerroHostEventKind.PointerMoved, Flags = 4u, Window = 10UL, TimestampMs = 109UL, F32_0 = 42.5f, F32_1 = 84.25f, U64_0 = 7UL, I32_0 = 2 },
            new() { Kind = FerroHostEventKind.PointerButton, Flags = 1u | (1u << 4), Window = 10UL, TimestampMs = 110UL, F32_0 = 10f, F32_1 = 20f, I32_0 = 1, U64_0 = 7UL },
            new() { Kind = FerroHostEventKind.PointerWheel, Flags = 0u, Window = 10UL, TimestampMs = 111UL, F32_0 = 10f, F32_1 = 20f, F32_2 = -1.5f, F32_3 = 3.0f, U64_0 = 7UL },
            new() { Kind = FerroHostEventKind.PointerEntered, Window = 10UL, TimestampMs = 112UL, F32_0 = 5f, F32_1 = 6f, U64_0 = 7UL },
            new() { Kind = FerroHostEventKind.PointerLeft, Window = 10UL, TimestampMs = 113UL, F32_0 = 5f, F32_1 = 6f, U64_0 = 7UL },
            CreateTextRecord(FerroHostEventKind.Ime, 10UL, 114UL, "pre", flags: (uint)FerroHostImeKind.Preedit, i32_0: 1, i32_1: 3),
            new() { Kind = FerroHostEventKind.UserEvent, Window = 0UL, TimestampMs = 115UL, U64_0 = 0x1122UL, U64_1 = 0x3344UL },
            new() { Kind = FerroHostEventKind.Destroyed, Window = 10UL, TimestampMs = 116UL },
            new() { Kind = FerroHostEventKind.Resumed, Window = 10UL, TimestampMs = 117UL },
            new() { Kind = FerroHostEventKind.Exiting, Window = 0UL, TimestampMs = 118UL },
            new() { Kind = FerroHostEventKind.PointerCancel, Flags = 4u, Window = 10UL, TimestampMs = 119UL, F32_0 = 12f, F32_1 = 34f, U64_0 = 7UL },
            new() { Kind = FerroHostEventKind.Touch, Flags = 1u | (2u << 4), Window = 10UL, TimestampMs = 120UL, F32_0 = 50f, F32_1 = 60f, F32_2 = 0.75f, U64_0 = 9UL },
            new() { Kind = FerroHostEventKind.PinchGesture, Flags = 1u, Window = 10UL, TimestampMs = 121UL, F32_0 = 100f, F32_1 = 120f, F32_2 = 1.25f, F32_3 = 0.5f, I32_0 = 1 },
            new() { Kind = FerroHostEventKind.Suspended, Window = 10UL, TimestampMs = 122UL },
            new() { Kind = FerroHostEventKind.MemoryWarning, Window = 0UL, TimestampMs = 123UL },
            new() { Kind = FerroHostEventKind.ThemeChanged, Flags = 1u, Window = 10UL, TimestampMs = 124UL },
        };

        byte[] buffer = BuildEventRing(records);
        var reader = new FerroEventReader(buffer);
        Assert.True(reader.IsValid);
        Assert.Equal(records.Length, reader.EventCount);
        Assert.Equal(records.Length, reader.AsSpan().Length);
        Assert.Equal(buffer.Length, reader.TotalBytes);

        var mapped = new List<ProGpuInputEvent>();
        foreach (FerroHostEventRecord rec in reader)
        {
            mapped.Add(FerroEventMapper.MapEvent(in rec));
        }

        Assert.Equal(records.Length, mapped.Count);
        Assert.Equal(ProGpuEventKind.Resized, mapped[0].Kind);
        Assert.Equal(1600, mapped[0].PhysicalWidth);
        Assert.Equal(ProGpuEventKind.Moved, mapped[1].Kind);
        Assert.Equal(240f, mapped[1].Y);
        Assert.Equal(2.0, mapped[2].ScaleFactor);
        Assert.True(mapped[3].Focused);
        Assert.Equal(ProGpuEventKind.CloseRequested, mapped[4].Kind);
        Assert.Equal(30f, mapped[5].Width);
        Assert.Equal(ProGpuWindowState.Maximized, mapped[6].WindowState);
        Assert.True(mapped[6].Occluded);
        Assert.Equal(ProGpuEventKind.KeyDown, mapped[7].Kind);
        Assert.Equal(ProGpuKey.A, mapped[7].Key);
        Assert.Equal(ProGpuModifiers.Control, mapped[7].Modifiers);
        Assert.Equal("Hi Ł!", mapped[8].Text);
        Assert.Equal(ProGpuPointerDeviceKind.Touch, mapped[9].PointerDeviceKind);
        Assert.Equal(ProGpuModifiers.Shift, mapped[9].Modifiers);
        Assert.Equal(ProGpuEventKind.PointerPressed, mapped[10].Kind);
        Assert.Equal(ProGpuMouseButton.Right, mapped[10].MouseButton);
        Assert.Equal(ProGpuModifiers.Alt, mapped[10].Modifiers);
        Assert.Equal(3.0f, mapped[11].DeltaY);
        Assert.Equal(ProGpuEventKind.PointerEntered, mapped[12].Kind);
        Assert.Equal(ProGpuEventKind.PointerLeft, mapped[13].Kind);
        Assert.Equal(ProGpuEventKind.ImePreedit, mapped[14].Kind);
        Assert.Equal("pre", mapped[14].Text);
        Assert.Equal(1, mapped[14].ImeCursorStart);
        Assert.Equal(3, mapped[14].ImeCursorEnd);
        Assert.Equal(0x1122UL, mapped[15].UserTag);
        Assert.Equal(0x3344UL, mapped[15].UserPayload);
        Assert.Equal(ProGpuEventKind.Destroyed, mapped[16].Kind);
        Assert.Equal(ProGpuEventKind.Resumed, mapped[17].Kind);
        Assert.Equal(ProGpuEventKind.Exiting, mapped[18].Kind);
        Assert.Equal(ProGpuEventKind.PointerCancel, mapped[19].Kind);
        Assert.Equal(ProGpuEventKind.Touch, mapped[20].Kind);
        Assert.Equal(0.75f, mapped[20].Pressure);
        Assert.Equal(1u, mapped[20].TouchPhase);
        Assert.Equal(ProGpuEventKind.PinchGesture, mapped[21].Kind);
        Assert.Equal(1.25f, mapped[21].DeltaX);
        Assert.Equal(ProGpuEventKind.Suspended, mapped[22].Kind);
        Assert.Equal(ProGpuEventKind.MemoryWarning, mapped[23].Kind);
        Assert.Equal(ProGpuEventKind.ThemeChanged, mapped[24].Kind);
        Assert.True(mapped[24].ThemeIsDark);

        // Reset + TryReadNext roundtrip
        reader.Reset();
        Assert.Equal(records.Length, reader.RemainingCount);
        Assert.True(reader.TryReadNext(out FerroHostEventRecord first));
        Assert.Equal(FerroHostEventKind.Resized, first.Kind);
    }

    [Fact]
    public void FerroEventReader_RejectsMalformedRingBuffers()
    {
        Assert.False(new FerroEventReader(ReadOnlySpan<byte>.Empty).IsValid);
        Assert.False(new FerroEventReader(new byte[15]).IsValid);

        byte[] badMagic = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(0, 4), 0xDEADBEEFu);
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(4, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(12, 4), 16u);
        Assert.False(new FerroEventReader(badMagic).IsValid);

        byte[] truncated = new byte[16 + 48];
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(0, 4), FerroHostConstants.EventRingMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(8, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(12, 4), (uint)truncated.Length);
        Assert.False(new FerroEventReader(truncated).IsValid);
    }

    [Fact]
    public void FerroEventMapper_RemapsFerroModifiersKeysAndDeviceKindsAccurately()
    {
        // Alt (bit 0 in FerroUI) != Shift (bit 2 in FerroUI)
        Assert.Equal(ProGpuModifiers.Alt, FerroEventMapper.MapModifiers(1u));
        Assert.Equal(ProGpuModifiers.Control, FerroEventMapper.MapModifiers(2u));
        Assert.Equal(ProGpuModifiers.Shift, FerroEventMapper.MapModifiers(4u));
        Assert.Equal(ProGpuModifiers.Super, FerroEventMapper.MapModifiers(8u));
        Assert.Equal(ProGpuModifiers.CapsLock, FerroEventMapper.MapModifiers(16u));
        Assert.Equal(ProGpuModifiers.NumLock, FerroEventMapper.MapModifiers(32u));
        Assert.Equal(
            ProGpuModifiers.Alt | ProGpuModifiers.Shift | ProGpuModifiers.Control,
            FerroEventMapper.MapModifiers(1u | 2u | 4u));

        // Pointer device kind: 0=Mouse, 1=Keyboard->Unknown, 2=Touch, 3=Pen
        Assert.Equal(ProGpuPointerDeviceKind.Mouse, FerroEventMapper.MapPointerDeviceKind(0));
        Assert.Equal(ProGpuPointerDeviceKind.Unknown, FerroEventMapper.MapPointerDeviceKind(1));
        Assert.Equal(ProGpuPointerDeviceKind.Touch, FerroEventMapper.MapPointerDeviceKind(2));
        Assert.Equal(ProGpuPointerDeviceKind.Pen, FerroEventMapper.MapPointerDeviceKind(3));

        // FerroUI Key ordinals -> GLFW-compatible ProGpuKey
        Assert.Equal(ProGpuKey.Backspace, FerroEventMapper.MapKey(2));
        Assert.Equal(ProGpuKey.Tab, FerroEventMapper.MapKey(3));
        Assert.Equal(ProGpuKey.Enter, FerroEventMapper.MapKey(6));
        Assert.Equal(ProGpuKey.Escape, FerroEventMapper.MapKey(13));
        Assert.Equal(ProGpuKey.Space, FerroEventMapper.MapKey(18));
        Assert.Equal(ProGpuKey.Left, FerroEventMapper.MapKey(23));
        Assert.Equal(ProGpuKey.Up, FerroEventMapper.MapKey(24));
        Assert.Equal(ProGpuKey.Right, FerroEventMapper.MapKey(25));
        Assert.Equal(ProGpuKey.Down, FerroEventMapper.MapKey(26));
        Assert.Equal(ProGpuKey.Delete, FerroEventMapper.MapKey(32));
        Assert.Equal(ProGpuKey.D0, FerroEventMapper.MapKey(34));
        Assert.Equal(ProGpuKey.D9, FerroEventMapper.MapKey(43));
        Assert.Equal(ProGpuKey.A, FerroEventMapper.MapKey(44));
        Assert.Equal(ProGpuKey.Z, FerroEventMapper.MapKey(69));
        Assert.Equal(ProGpuKey.F1, FerroEventMapper.MapKey(90));
        Assert.Equal(ProGpuKey.F12, FerroEventMapper.MapKey(101));
        Assert.Equal(ProGpuKey.ShiftLeft, FerroEventMapper.MapKey(116));
        Assert.Equal(ProGpuKey.ControlLeft, FerroEventMapper.MapKey(118));
        Assert.Equal(ProGpuKey.AltLeft, FerroEventMapper.MapKey(120));
        Assert.Equal(ProGpuKey.Unknown, FerroEventMapper.MapKey(0));
        Assert.Equal(ProGpuKey.Unknown, FerroEventMapper.MapKey(999));
    }

    private static FerroHostEventRecord CreateTextRecord(
        FerroHostEventKind kind,
        ulong window,
        ulong ts,
        string text,
        uint flags = 0u,
        int i32_0 = 0,
        int i32_1 = 0)
    {
        var rec = new FerroHostEventRecord
        {
            Kind = kind,
            Flags = flags,
            Window = window,
            TimestampMs = ts,
            I32_0 = i32_0,
            I32_1 = i32_1,
        };
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        rec.TextLen = (uint)bytes.Length;
        Span<byte> dst = rec.TextUtf8;
        bytes.CopyTo(dst);
        return rec;
    }

    private static byte[] BuildEventRing(ReadOnlySpan<FerroHostEventRecord> records)
    {
        int totalBytes = 16 + records.Length * 96;
        byte[] buf = new byte[totalBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), FerroHostConstants.EventRingMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), FerroHostConstants.EventRingVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), (uint)records.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), (uint)totalBytes);
        MemoryMarshal.AsBytes(records).CopyTo(buf.AsSpan(16));
        return buf;
    }

    [Fact]
    public void TargetHitTestRect_WasmSignatureAndEnumDiscriminantsMatchHostCApiV15()
    {
        Assert.Equal(0u, (uint)FerroHostHitTestRectMode.Window);
        Assert.Equal(1u, (uint)FerroHostHitTestRectMode.Crossing);

        System.Type? wasmSigs = typeof(FerroHostNative).GetNestedType(
            "WasmInteropSignatures",
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(wasmSigs);

        System.Reflection.MethodInfo? sig = wasmSigs!.GetMethod(
            "Sig_ILFFFFIIII",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(sig);

        var dllImport = (DllImportAttribute?)System.Attribute.GetCustomAttribute(sig!, typeof(DllImportAttribute));
        Assert.NotNull(dllImport);
        Assert.Equal("ferro_host_target_hit_test_rect", dllImport!.EntryPoint);
        Assert.Equal(typeof(int), sig!.ReturnType);

        System.Reflection.ParameterInfo[] parms = sig.GetParameters();
        Assert.Equal(9, parms.Length);
        Assert.Equal(typeof(ulong), parms[0].ParameterType);
        Assert.Equal(typeof(float), parms[1].ParameterType);
        Assert.Equal(typeof(float), parms[2].ParameterType);
        Assert.Equal(typeof(float), parms[3].ParameterType);
        Assert.Equal(typeof(float), parms[4].ParameterType);
        Assert.Equal(typeof(uint), parms[5].ParameterType);
        Assert.Equal(typeof(void*), parms[6].ParameterType);
        Assert.Equal(typeof(uint), parms[7].ParameterType);
        Assert.Equal(typeof(uint*), parms[8].ParameterType);

        Assert.NotNull(typeof(FerroHostNative).GetMethod(nameof(FerroHostNative.TargetHitTestRect)));
    }

    [ThreadStatic]
    private static HitTestRectStubCapture s_hitTestCapture;

    private struct HitTestRectStubCapture
    {
        public ulong Target;
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public uint Mode;
        public bool HadNullBuffer;
        public uint Capacity;
        public int ReturnStatus;
        public uint SimulatedTotal;
        public uint ReleasedCount;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StubReleaseAny(ulong handle)
    {
        _ = handle;
        s_hitTestCapture.ReleasedCount++;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StubTargetHitTestRect(
        ulong target,
        float x,
        float y,
        float width,
        float height,
        uint mode,
        FerroHostHitResult* outHits,
        uint capacity,
        uint* outTotal)
    {
        s_hitTestCapture.Target = target;
        s_hitTestCapture.X = x;
        s_hitTestCapture.Y = y;
        s_hitTestCapture.Width = width;
        s_hitTestCapture.Height = height;
        s_hitTestCapture.Mode = mode;
        s_hitTestCapture.HadNullBuffer = outHits == null;
        s_hitTestCapture.Capacity = capacity;

        if (s_hitTestCapture.ReturnStatus != (int)FerroHostStatus.Ok)
        {
            return s_hitTestCapture.ReturnStatus;
        }

        uint total = s_hitTestCapture.SimulatedTotal;
        if (outTotal != null)
        {
            *outTotal = total;
        }

        if (outHits != null)
        {
            uint toWrite = total < capacity ? total : capacity;
            for (uint i = 0; i < toWrite; i++)
            {
                outHits[i] = new FerroHostHitResult
                {
                    VisualId = 100u + i,
                    UserTag = 0xABCD_0000UL | i,
                    LocalX = x + i,
                    LocalY = y + i,
                };
            }
        }

        return (int)FerroHostStatus.Ok;
    }

    [Fact]
    public void FerroRenderTarget_HitTestRect_DispatchesValidatesAndHandlesLegacyAbi()
    {
        s_hitTestCapture = new HitTestRectStubCapture
        {
            ReturnStatus = (int)FerroHostStatus.Ok,
            SimulatedTotal = 3u,
        };

        FerroHostApi api = default;
        api.AbiVersion = FerroHostConstants.AbiVersion;
        api.StructSize = (uint)sizeof(FerroHostApi);
        api.ReleaseAny = &StubReleaseAny;
        api.TargetHitTestRect = &StubTargetHitTestRect;

        using (var target = new FerroRenderTarget(&api, 0x0042UL))
        {
            Assert.True(target.SupportsHitTestRect);

            // Truncated buffer call (capacity 2 < total 3) in Window mode
            Span<FerroHostHitResult> hits = stackalloc FerroHostHitResult[2];
            int total = target.HitTestRect(10f, 20f, 150f, 80f, hits);
            Assert.Equal(3, total);
            Assert.Equal(0x0042UL, s_hitTestCapture.Target);
            Assert.Equal(10f, s_hitTestCapture.X);
            Assert.Equal(20f, s_hitTestCapture.Y);
            Assert.Equal(150f, s_hitTestCapture.Width);
            Assert.Equal(80f, s_hitTestCapture.Height);
            Assert.Equal((uint)FerroHostHitTestRectMode.Window, s_hitTestCapture.Mode);
            Assert.False(s_hitTestCapture.HadNullBuffer);
            Assert.Equal(2u, s_hitTestCapture.Capacity);
            Assert.Equal(100u, hits[0].VisualId);
            Assert.Equal(0xABCD_0000UL, hits[0].UserTag);
            Assert.Equal(101u, hits[1].VisualId);

            // Empty buffer count-only query in Crossing mode
            Assert.True(target.TryHitTestRect(
                0f, 0f, 0f, 0f, Span<FerroHostHitResult>.Empty, out int emptyTotal, FerroHostHitTestRectMode.Crossing));
            Assert.Equal(3, emptyTotal);
            Assert.Equal((uint)FerroHostHitTestRectMode.Crossing, s_hitTestCapture.Mode);
            Assert.True(s_hitTestCapture.HadNullBuffer);
            Assert.Equal(0u, s_hitTestCapture.Capacity);

            // Native Unsupported returns false cleanly in TryHitTestRect
            s_hitTestCapture.ReturnStatus = (int)FerroHostStatus.Unsupported;
            Assert.False(target.TryHitTestRect(0f, 0f, 10f, 10f, hits, out int unsupTotal));
            Assert.Equal(0, unsupTotal);
            s_hitTestCapture.ReturnStatus = (int)FerroHostStatus.Ok;

            // Argument validation rejects non-finite coordinates, negative dimensions, and invalid modes
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(float.NaN, 0f, 10f, 10f, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, float.PositiveInfinity, 10f, 10f, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, 0f, -1f, 10f, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, 0f, 10f, -0.5f, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, 0f, float.NaN, 10f, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, 0f, 10f, float.NegativeInfinity, Span<FerroHostHitResult>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => target.HitTestRect(0f, 0f, 10f, 10f, Span<FerroHostHitResult>.Empty, (FerroHostHitTestRectMode)2));
        }
        Assert.Equal(1u, s_hitTestCapture.ReleasedCount);

        // Disposed target throws ObjectDisposedException
        var disposedTarget = new FerroRenderTarget(&api, 0x0043UL);
        disposedTarget.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposedTarget.HitTestRect(0f, 0f, 10f, 10f, Span<FerroHostHitResult>.Empty));

        // Legacy v1.4 table (76 slots) degrades gracefully
        FerroHostApi legacyApi = api;
        legacyApi.StructSize = (uint)(8 + 76 * sizeof(nint));
        using (var legacyTarget = new FerroRenderTarget(&legacyApi, 0x0044UL))
        {
            Assert.False(legacyTarget.SupportsHitTestRect);
            Assert.False(legacyTarget.TryHitTestRect(0f, 0f, 10f, 10f, Span<FerroHostHitResult>.Empty, out int legacyTotal));
            Assert.Equal(0, legacyTotal);
            var ex = Assert.Throws<FerroHostException>(() => legacyTarget.HitTestRect(0f, 0f, 10f, 10f, Span<FerroHostHitResult>.Empty));
            Assert.Equal(FerroHostStatus.Unsupported, ex.Status);
        }
    }
}
