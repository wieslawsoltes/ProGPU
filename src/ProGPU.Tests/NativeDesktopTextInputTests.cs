using System.Buffers.Binary;
using System.Text;
using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class NativeDesktopTextInputTests
{
    [Fact]
    public void CompositionStateEnforcesPasswordSuppressionAndClearBeforeCommit()
    {
        var state = new NativeDesktopTextInputCompositionState();
        List<string> events = [];
        state.CompositionChanged += (text, caret) => events.Add($"comp:{text}:{caret}");
        state.TextCommitted += text => events.Add($"commit:{text}");

        // Unfocused updates must be ignored.
        state.UpdateComposition("ni", 2);
        Assert.Empty(events);

        // Normal focus enters and anchors candidate position when composition starts.
        var initial = new NativeTextInputState(12.5, 34.5, 2, 18);
        Assert.True(state.EnterFocus(initial));
        state.UpdateComposition("ni hao", 6);
        Assert.True(state.IsComposing);
        Assert.Equal(initial, state.EffectiveAnchor);

        // Updating caret while composing keeps original composition anchor for candidate window stability.
        var moved = new NativeTextInputState(80, 34.5, 2, 18);
        Assert.True(state.UpdateState(moved));
        Assert.Equal(initial, state.EffectiveAnchor);

        // Deduplicated update does not emit a duplicate event; out-of-range caret clamps cleanly.
        state.UpdateComposition("ni hao", 99);
        Assert.Single(events);
        Assert.Equal("comp:ni hao:6", events[0]);

        // Commit clears active preedit BEFORE emitting committed text.
        state.CommitText("你好");
        Assert.False(state.IsComposing);
        Assert.Equal(moved, state.EffectiveAnchor);
        Assert.Equal(["comp:ni hao:6", "comp::-1", "commit:你好"], events);

        // Switching to a password field cancels active composition and suppresses further IME composition.
        events.Clear();
        state.UpdateComposition("abc", 3);
        Assert.True(state.IsComposing);
        Assert.False(state.UpdateState(new NativeTextInputState(10, 20, 2, 18, IsPassword: true)));
        Assert.False(state.IsFocused);
        Assert.False(state.IsComposing);
        state.UpdateComposition("secret", 6);
        state.CommitText("secret");
        Assert.Equal(["comp:abc:3", "comp::-1"], events);

        // Idempotent disposal.
        state.Dispose();
        state.Dispose();
        Assert.True(state.IsDisposed);
        Assert.False(state.EnterFocus(initial));
    }

    [Fact]
    public void CaretStateSanitizesNonFiniteAndSmallDimensions()
    {
        var raw = new NativeTextInputState(double.NaN, double.PositiveInfinity, -5, 0, IsPassword: false, IsMultiline: true);
        NativeTextInputState sanitized = raw.Sanitize();
        Assert.Equal(0d, sanitized.CaretX);
        Assert.Equal(0d, sanitized.CaretY);
        Assert.Equal(1d, sanitized.CaretWidth);
        Assert.Equal(1d, sanitized.CaretHeight);
        Assert.True(sanitized.IsMultiline);
    }

    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("hello", -1, -1)]
    [InlineData("hello", 3, 3)]
    [InlineData("你好", 3, 1)]
    [InlineData("你好", 6, 2)]
    [InlineData("a😀b", 5, 3)]
    [InlineData("a😀b", 99, 4)]
    public void Utf8ByteOffsetConvertsMonotonicallyToUtf16Index(string text, int byteOffset, int expectedUtf16)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        Assert.Equal(expectedUtf16, NativeDesktopTextInputCompositionState.Utf8ByteOffsetToUtf16Index(utf8, byteOffset));
    }

    [Fact]
    public void X11IBusAddressAndKeySymHelpersParseAndMapDeterministically()
    {
        Assert.True(X11IBusDesktopTextInputSession.TryParseUnixAddress(
            "unix:path=/tmp/ibus-1000/bus,guid=abc123", out string fsPath));
        Assert.Equal("/tmp/ibus-1000/bus", fsPath);

        Assert.True(X11IBusDesktopTextInputSession.TryParseUnixAddress(
            "unix:abstract=/tmp/dbus-ibus,guid=xyz", out string absPath));
        Assert.Equal("\0/tmp/dbus-ibus", absPath);

        Assert.False(X11IBusDesktopTextInputSession.TryParseUnixAddress("tcp:host=localhost,port=1234", out _));

        Assert.Equal((uint)'a', X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym('A', shift: false));
        Assert.Equal((uint)'A', X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym('A', shift: true));
        Assert.Equal(0xFF08u, X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym(0x08, shift: false));
        Assert.Equal(0xFF0Du, X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym(0x0D, shift: false));
        Assert.Equal(0xFF1Bu, X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym(0x1B, shift: false));
        Assert.Equal(0u, X11IBusDesktopTextInputSession.MapVirtualKeyToX11KeySym(0x70, shift: false));
    }

    [Fact]
    public void X11IBusDBusWireFramingAndIBusTextVariantDecodeRoundTrip()
    {
        byte[] msg = X11IBusDesktopTextInputSession.BuildDBusMessage(
            1, 42u, "/org/freedesktop/IBus", "org.freedesktop.IBus", "CreateInputContext",
            "org.freedesktop.IBus", "s", [6, 0, 0, 0, (byte)'p', (byte)'r', (byte)'o', (byte)'g', (byte)'p', (byte)'u', 0]);
        Assert.Equal((byte)'l', msg[0]);
        Assert.Equal((byte)1, msg[1]);
        Assert.Equal((byte)1, msg[3]);
        Assert.Equal(11u, BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(4, 4)));
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(8, 4)));

        // Build minimal IBusText variant: sig "(sa{sv}sv)" -> struct aligned to 8 -> "IBusText", empty dict, "你好", empty attr variant.
        var body = new List<byte>();
        byte[] sig = Encoding.ASCII.GetBytes("(sa{sv}sv)");
        body.Add((byte)sig.Length);
        body.AddRange(sig);
        body.Add(0);
        while (body.Count % 8 != 0) body.Add(0);
        AppendDBusString(body, "IBusText");
        while (body.Count % 4 != 0) body.Add(0);
        body.AddRange([0, 0, 0, 0]); // empty dict a{sv}
        while (body.Count % 8 != 0) body.Add(0);
        AppendDBusString(body, "你好");
        body.Add(0); // empty variant signature
        body.Add(0);
        while (body.Count % 4 != 0) body.Add(0);
        body.AddRange([2, 0, 0, 0]); // cursor_pos = 2

        Assert.True(X11IBusDesktopTextInputSession.TryExtractIBusTextVariant(
            body.ToArray(), out string decoded, out int nextOffset));
        Assert.Equal("你好", decoded);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(body.ToArray().AsSpan(nextOffset, 4)));

        static void AppendDBusString(List<byte> target, string value)
        {
            while (target.Count % 4 != 0) target.Add(0);
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)utf8.Length);
            foreach (byte b in len) target.Add(b);
            target.AddRange(utf8);
            target.Add(0);
        }
    }

    [Fact]
    public void NativeDesktopTextInputRejectsNullAndFailsClosedWithoutNativeHandles()
    {
        Assert.Throws<ArgumentNullException>(() => NativeDesktopTextInput.TryAttach(null!));
        Assert.Null(MacOsDesktopTextInputSession.TryAttach(0));
        Assert.Null(Win32DesktopTextInputSession.TryAttach(0));
        Assert.Null(WaylandDesktopTextInputSession.TryAttach(0, 0));
    }
}
