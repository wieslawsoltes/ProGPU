using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Windowing;

namespace ProGPU.Backend;

/// <summary>
/// Built-in pure-managed Linux X11 IBus client over Unix domain socket D-Bus (zero third-party or libdbus dependencies).
/// </summary>
internal sealed partial class X11IBusDesktopTextInputSession : INativeDesktopTextInputSession
{
    private const uint IBusCapPreeditText = 1u << 0;
    private const uint IBusCapFocus = 1u << 3;
    private const uint IBusShiftMask = 1u << 0;
    private const uint IBusControlMask = 1u << 2;
    private const byte DBusMsgMethodCall = 1;
    private const byte DBusMsgMethodReturn = 2;
    private const byte DBusMsgError = 3;
    private const byte DBusMsgSignal = 4;

    private readonly IWindow _window;
    private readonly Socket _socket;
    private readonly NativeDesktopTextInputCompositionState _state = new();
    private readonly string _inputContextPath;
    private uint _nextSerial = 1;
    private bool _disposed;

    private X11IBusDesktopTextInputSession(IWindow window, Socket socket, string inputContextPath)
    {
        _window = window;
        _socket = socket;
        _inputContextPath = inputContextPath;
    }

    public bool ForwardsKeys => !_disposed;

    public event Action<string, int>? CompositionChanged
    {
        add => _state.CompositionChanged += value;
        remove => _state.CompositionChanged -= value;
    }

    public event Action<string>? TextCommitted
    {
        add => _state.TextCommitted += value;
        remove => _state.TextCommitted -= value;
    }

    internal static bool HasIBusAddress(string display) => TryResolveIBusAddress(display) is not null;

    internal static string? TryResolveIBusAddress(string? display)
    {
        string? envAddr = Environment.GetEnvironmentVariable("IBUS_ADDRESS");
        if (!string.IsNullOrEmpty(envAddr))
            return envAddr;

        if (string.IsNullOrEmpty(display))
            return null;

        try
        {
            string? config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config))
                config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

            int colon = display.IndexOf(':');
            if (colon < 0)
                return null;

            string number = display[(colon + 1)..].Split('.')[0];
            string directory = Path.Combine(config, "ibus", "bus");
            if (!Directory.Exists(directory))
                return null;

            string[] files = Directory.GetFiles(directory, $"*-unix-{number}");
            foreach (string file in files)
            {
                foreach (string line in File.ReadLines(file))
                {
                    if (line.StartsWith("IBUS_ADDRESS=", StringComparison.Ordinal))
                    {
                        string candidate = line["IBUS_ADDRESS=".Length..].Trim().Trim('\'', '"');
                        if (candidate.Length > 0)
                            return candidate;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return null;
    }

    internal static bool TryParseUnixAddress(string address, out string endpointPath)
    {
        endpointPath = string.Empty;
        if (!address.StartsWith("unix:", StringComparison.Ordinal))
            return false;

        foreach (string part in address[5..].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("path=", StringComparison.Ordinal))
            {
                endpointPath = Uri.UnescapeDataString(part[5..]);
                return endpointPath.Length > 0;
            }
            if (part.StartsWith("abstract=", StringComparison.Ordinal))
            {
                endpointPath = "\0" + Uri.UnescapeDataString(part[9..]);
                return endpointPath.Length > 1;
            }
        }

        return false;
    }

    internal static X11IBusDesktopTextInputSession? TryAttach(IWindow window)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        string? address = TryResolveIBusAddress(Environment.GetEnvironmentVariable("DISPLAY"));
        if (address is null || !TryParseUnixAddress(address, out string endpointPath))
            return null;

        Socket? socket = null;
        try
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
            {
                ReceiveTimeout = 1000,
                SendTimeout = 1000,
            };
            socket.Connect(new UnixDomainSocketEndPoint(endpointPath));
            if (!AuthenticateDBus(socket))
            {
                socket.Dispose();
                return null;
            }

            uint serial = 1;
            // Handshake: org.freedesktop.DBus.Hello
            SendMessage(socket, DBusMsgMethodCall, serial++, "/org/freedesktop/DBus", "org.freedesktop.DBus",
                "Hello", "org.freedesktop.DBus", string.Empty, []);
            if (!WaitForReply(socket, serial - 1, null, out _))
            {
                socket.Dispose();
                return null;
            }

            // Create IBus InputContext
            byte[] createBody = EncodeString("progpu");
            SendMessage(socket, DBusMsgMethodCall, serial++, "/org/freedesktop/IBus", "org.freedesktop.IBus",
                "CreateInputContext", "org.freedesktop.IBus", "s", createBody);
            if (!WaitForReply(socket, serial - 1, null, out DBusMessage reply) ||
                !TryReadString(reply.Body, out string contextPath) ||
                string.IsNullOrEmpty(contextPath))
            {
                socket.Dispose();
                return null;
            }

            var session = new X11IBusDesktopTextInputSession(window, socket, contextPath) { _nextSerial = serial };
            // Enable preedit + focus capabilities.
            byte[] capBody = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(capBody, IBusCapPreeditText | IBusCapFocus);
            session.CallFireAndForget("SetCapabilities", "u", capBody);
            return session;
        }
        catch
        {
            socket?.Dispose();
            return null;
        }
    }

    public void NotifyFocusEnter(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        if (!_state.EnterFocus(state))
        {
            CallFireAndForget("Reset", string.Empty, []);
            CallFireAndForget("FocusOut", string.Empty, []);
            return;
        }

        CallFireAndForget("FocusIn", string.Empty, []);
        SendCursorLocation();
    }

    public void NotifyFocusLeave()
    {
        if (_disposed)
            return;

        _state.LeaveFocus();
        CallFireAndForget("Reset", string.Empty, []);
        CallFireAndForget("FocusOut", string.Empty, []);
    }

    public void UpdateState(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        if (!_state.UpdateState(state))
        {
            CallFireAndForget("Reset", string.Empty, []);
            CallFireAndForget("FocusOut", string.Empty, []);
            return;
        }

        SendCursorLocation();
    }

    public void Pump()
    {
        if (_disposed)
            return;

        try
        {
            while (_socket.Available > 0 && TryReadMessage(_socket, out DBusMessage msg))
                HandleIncomingMessage(msg);
        }
        catch
        {
        }
    }

    public bool ProcessKeyEvent(int virtualKey, bool shift, bool control)
    {
        if (_disposed || !_state.IsFocused || _state.IsPassword)
            return false;

        uint keySym = MapVirtualKeyToX11KeySym(virtualKey, shift);
        if (keySym == 0)
            return false;

        uint stateMask = (shift ? IBusShiftMask : 0u) | (control ? IBusControlMask : 0u);
        byte[] body = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), keySym);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8, 4), stateMask);

        try
        {
            uint serial = _nextSerial++;
            SendMessage(_socket, DBusMsgMethodCall, serial, _inputContextPath, "org.freedesktop.IBus.InputContext",
                "ProcessKeyEvent", "org.freedesktop.IBus", "uuu", body);
            if (WaitForReply(_socket, serial, HandleIncomingMessage, out DBusMessage reply) &&
                reply.Body.Length >= 4)
            {
                return BinaryPrimitives.ReadUInt32LittleEndian(reply.Body) != 0;
            }
        }
        catch
        {
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _state.Dispose();
        try
        {
            CallFireAndForget("Destroy", string.Empty, []);
        }
        catch
        {
        }
        try
        {
            _socket.Dispose();
        }
        catch
        {
        }
    }

    private void SendCursorLocation()
    {
        NativeTextInputState anchor = _state.EffectiveAnchor;
        var origin = _window.Position;
        byte[] body = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), origin.X + (int)Math.Floor(anchor.CaretX));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), origin.Y + (int)Math.Floor(anchor.CaretY));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), Math.Max(1, (int)Math.Ceiling(anchor.CaretWidth)));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), Math.Max(1, (int)Math.Ceiling(anchor.CaretHeight)));
        CallFireAndForget("SetCursorLocation", "iiii", body);
    }

    private void CallFireAndForget(string member, string signature, byte[] body)
    {
        try
        {
            SendMessage(_socket, DBusMsgMethodCall, _nextSerial++, _inputContextPath,
                "org.freedesktop.IBus.InputContext", member, "org.freedesktop.IBus", signature, body, noReplyExpected: true);
        }
        catch
        {
        }
    }

    private void HandleIncomingMessage(DBusMessage msg)
    {
        if (msg.Type != DBusMsgSignal)
            return;

        switch (msg.Member)
        {
            case "CommitText":
                if (TryExtractIBusTextVariant(msg.Body, out string committed, out _))
                    _state.CommitText(committed);
                break;

            case "UpdatePreeditText":
                if (TryExtractIBusTextVariant(msg.Body, out string preedit, out int offset))
                {
                    int cursorPos = offset + 4 <= msg.Body.Length
                        ? (int)BinaryPrimitives.ReadUInt32LittleEndian(msg.Body.AsSpan(offset, 4))
                        : preedit.Length;
                    bool visible = offset + 8 > msg.Body.Length ||
                        BinaryPrimitives.ReadUInt32LittleEndian(msg.Body.AsSpan(offset + 4, 4)) != 0;
                    if (visible)
                        _state.UpdateComposition(preedit, cursorPos);
                    else
                        _state.CancelComposition();
                }
                break;

            case "HidePreeditText":
                _state.CancelComposition();
                break;
        }
    }

    /// <summary>
    /// Extracts the string payload from an IBusText D-Bus variant <c>v = (sa{sv}sv)</c>:
    /// variant signature, struct aligned to 8 bytes, type name "IBusText", attachments dict, and text string.
    /// </summary>
    internal static bool TryExtractIBusTextVariant(ReadOnlySpan<byte> body, out string text, out int nextOffset)
    {
        text = string.Empty;
        nextOffset = 0;
        int pos = 0;
        // Variant signature: byte len + signature + NUL
        if (pos >= body.Length)
            return false;
        int sigLen = body[pos++];
        pos += sigLen + 1;
        pos = Align(pos, 8);
        if (pos > body.Length)
            return false;
        // Field 0: string ("IBusText")
        if (!TryReadStringAt(body, ref pos, out _))
            return false;
        // Field 1: array a{sv} (attachments) - uint32 byte length, padded to 8
        pos = Align(pos, 4);
        if (pos + 4 > body.Length)
            return false;
        int dictBytes = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
        pos += 4;
        pos = Align(pos, 8);
        if (dictBytes < 0 || pos + dictBytes > body.Length)
            return false;
        pos += dictBytes;
        // Field 2: string (actual text!)
        if (!TryReadStringAt(body, ref pos, out text))
            return false;
        // Skip remaining variant field (attributes v) if present to locate cursor_pos after variant.
        if (pos < body.Length)
        {
            int attrSigLen = body[pos++];
            if (pos + attrSigLen + 1 <= body.Length)
            {
                string attrSig = Encoding.ASCII.GetString(body.Slice(pos, attrSigLen));
                pos += attrSigLen + 1;
                if (attrSig == "(sa{sv}av)")
                {
                    pos = Align(pos, 8);
                    if (TryReadStringAt(body, ref pos, out _))
                    {
                        pos = Align(pos, 4);
                        if (pos + 4 <= body.Length)
                        {
                            int dLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
                            pos = Align(pos + 4, 8) + Math.Max(0, dLen);
                            pos = Align(pos, 4);
                            if (pos + 4 <= body.Length)
                            {
                                int arrLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
                                pos += 4 + Math.Max(0, arrLen);
                            }
                        }
                    }
                }
            }
        }
        nextOffset = Align(pos, 4);
        return true;
    }

    internal static uint MapVirtualKeyToX11KeySym(int virtualKey, bool shift) => virtualKey switch
    {
        >= 'A' and <= 'Z' => (uint)(shift ? virtualKey : (virtualKey - 'A' + 'a')),
        >= '0' and <= '9' => (uint)virtualKey,
        0x08 => 0xFF08u, // BackSpace
        0x09 => 0xFF09u, // Tab
        0x0D => 0xFF0Du, // Return
        0x1B => 0xFF1Bu, // Escape
        0x20 => 0x0020u, // space
        0x21 => 0xFF55u, // Page_Up
        0x22 => 0xFF56u, // Page_Down
        0x23 => 0xFF57u, // End
        0x24 => 0xFF50u, // Home
        0x25 => 0xFF51u, // Left
        0x26 => 0xFF52u, // Up
        0x27 => 0xFF53u, // Right
        0x28 => 0xFF54u, // Down
        0x2E => 0xFFFFu, // Delete
        186 => (uint)(shift ? ':' : ';'),
        187 => (uint)(shift ? '+' : '='),
        188 => (uint)(shift ? '<' : ','),
        189 => (uint)(shift ? '_' : '-'),
        190 => (uint)(shift ? '>' : '.'),
        191 => (uint)(shift ? '?' : '/'),
        192 => (uint)(shift ? '~' : '`'),
        219 => (uint)(shift ? '{' : '['),
        220 => (uint)(shift ? '|' : '\\'),
        221 => (uint)(shift ? '}' : ']'),
        222 => (uint)(shift ? '"' : '\''),
        _ => 0u,
    };

    private static bool AuthenticateDBus(Socket socket)
    {
        string uidHex = Convert.ToHexString(Encoding.ASCII.GetBytes(GetUidLinux().ToString())).ToLowerInvariant();
        byte[] auth = Encoding.ASCII.GetBytes($"\0AUTH EXTERNAL {uidHex}\r\n");
        SendAll(socket, auth);
        string? line = ReadAsciiLine(socket);
        if (line is null || !line.StartsWith("OK ", StringComparison.Ordinal))
            return false;

        SendAll(socket, "BEGIN\r\n"u8);
        return true;
    }

    private static string? ReadAsciiLine(Socket socket)
    {
        var sb = new StringBuilder();
        byte[] buf = new byte[1];
        while (sb.Length < 1024)
        {
            if (socket.Receive(buf, 0, 1, SocketFlags.None) <= 0)
                return null;
            char ch = (char)buf[0];
            if (ch == '\n')
                return sb.ToString().TrimEnd('\r');
            sb.Append(ch);
        }
        return null;
    }

    private static bool WaitForReply(Socket socket, uint serial, Action<DBusMessage>? onOther, out DBusMessage reply)
    {
        reply = default;
        for (int i = 0; i < 64; i++)
        {
            if (!TryReadMessage(socket, out DBusMessage msg))
                return false;

            if ((msg.Type == DBusMsgMethodReturn || msg.Type == DBusMsgError) && msg.ReplySerial == serial)
            {
                reply = msg;
                return msg.Type == DBusMsgMethodReturn;
            }
            onOther?.Invoke(msg);
        }
        return false;
    }

    internal static byte[] BuildDBusMessage(
        byte msgType, uint serial, string path, string iface, string member, string destination,
        string signature, ReadOnlySpan<byte> body, bool noReplyExpected = false)
    {
        var fields = new List<byte>(128);
        AddHeaderField(fields, 1, 'o', path);
        if (iface.Length > 0) AddHeaderField(fields, 2, 's', iface);
        AddHeaderField(fields, 3, 's', member);
        if (destination.Length > 0) AddHeaderField(fields, 6, 's', destination);
        if (signature.Length > 0) AddHeaderField(fields, 8, 'g', signature);

        int headerLen = Align(16 + fields.Count, 8);
        byte[] packet = new byte[headerLen + body.Length];
        packet[0] = (byte)'l'; // little-endian
        packet[1] = msgType;
        packet[2] = noReplyExpected ? (byte)1 : (byte)0;
        packet[3] = 1; // protocol version
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), serial);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12, 4), (uint)fields.Count);
        fields.CopyTo(packet, 16);
        body.CopyTo(packet.AsSpan(headerLen));
        return packet;
    }

    private static void SendMessage(
        Socket socket, byte msgType, uint serial, string path, string iface, string member,
        string destination, string signature, ReadOnlySpan<byte> body, bool noReplyExpected = false)
    {
        byte[] packet = BuildDBusMessage(msgType, serial, path, iface, member, destination, signature, body, noReplyExpected);
        SendAll(socket, packet);
    }

    private static void AddHeaderField(List<byte> fields, byte code, char sigChar, string value)
    {
        while (fields.Count % 8 != 0) fields.Add(0);
        fields.Add(code);
        fields.Add(1);
        fields.Add((byte)sigChar);
        fields.Add(0);
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (sigChar == 'g')
        {
            fields.Add((byte)utf8.Length);
        }
        else
        {
            while (fields.Count % 4 != 0) fields.Add(0);
            Span<byte> lenBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lenBytes, (uint)utf8.Length);
            foreach (byte b in lenBytes) fields.Add(b);
        }
        fields.AddRange(utf8);
        fields.Add(0);
    }

    private static bool TryReadMessage(Socket socket, out DBusMessage message)
    {
        message = default;
        byte[] fixedHeader = new byte[16];
        if (!ReceiveExact(socket, fixedHeader))
            return false;

        byte msgType = fixedHeader[1];
        uint bodyLen = BinaryPrimitives.ReadUInt32LittleEndian(fixedHeader.AsSpan(4, 4));
        uint fieldsLen = BinaryPrimitives.ReadUInt32LittleEndian(fixedHeader.AsSpan(12, 4));
        if (fieldsLen > 65536 || bodyLen > 1024 * 1024)
            return false;

        int paddedFields = Align((int)fieldsLen, 8);
        byte[] fieldsBuf = new byte[paddedFields];
        if (paddedFields > 0 && !ReceiveExact(socket, fieldsBuf))
            return false;

        byte[] body = new byte[bodyLen];
        if (bodyLen > 0 && !ReceiveExact(socket, body))
            return false;

        string member = string.Empty;
        uint replySerial = 0;
        ParseHeaderFields(fieldsBuf.AsSpan(0, (int)fieldsLen), ref member, ref replySerial);
        message = new DBusMessage(msgType, member, replySerial, body);
        return true;
    }

    private static void ParseHeaderFields(ReadOnlySpan<byte> fields, ref string member, ref uint replySerial)
    {
        int pos = 0;
        while (pos < fields.Length)
        {
            pos = Align(pos, 8);
            if (pos + 4 > fields.Length)
                break;

            byte code = fields[pos++];
            int sigLen = fields[pos++];
            if (pos + sigLen + 1 > fields.Length)
                break;
            char sigChar = (char)fields[pos];
            pos += sigLen + 1;

            if (sigChar == 'u')
            {
                pos = Align(pos, 4);
                if (pos + 4 > fields.Length) break;
                uint val = BinaryPrimitives.ReadUInt32LittleEndian(fields.Slice(pos, 4));
                pos += 4;
                if (code == 5) replySerial = val;
            }
            else if (sigChar is 's' or 'o')
            {
                if (!TryReadStringAt(fields, ref pos, out string str)) break;
                if (code == 3) member = str;
            }
            else if (sigChar == 'g')
            {
                if (pos >= fields.Length) break;
                int gLen = fields[pos++];
                pos += gLen + 1;
            }
            else
            {
                break;
            }
        }
    }

    private static byte[] EncodeString(string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        byte[] buf = new byte[4 + utf8.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)utf8.Length);
        utf8.CopyTo(buf, 4);
        return buf;
    }

    private static bool TryReadString(ReadOnlySpan<byte> data, out string value)
    {
        int pos = 0;
        return TryReadStringAt(data, ref pos, out value);
    }

    private static bool TryReadStringAt(ReadOnlySpan<byte> data, ref int pos, out string value)
    {
        value = string.Empty;
        pos = Align(pos, 4);
        if (pos + 4 > data.Length)
            return false;
        int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        if (len < 0 || pos + len + 1 > data.Length)
            return false;
        value = Encoding.UTF8.GetString(data.Slice(pos, len));
        pos += len + 1;
        return true;
    }

    private static int Align(int value, int alignment) => (value + (alignment - 1)) & ~(alignment - 1);

    private static void SendAll(Socket socket, ReadOnlySpan<byte> data)
    {
        int offset = 0;
        while (offset < data.Length)
            offset += socket.Send(data[offset..], SocketFlags.None);
    }

    private static bool ReceiveExact(Socket socket, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = socket.Receive(buffer, offset, buffer.Length - offset, SocketFlags.None);
            if (read <= 0)
                return false;
            offset += read;
        }
        return true;
    }

    private readonly record struct DBusMessage(byte Type, string Member, uint ReplySerial, byte[] Body);

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUidLinux();
}
