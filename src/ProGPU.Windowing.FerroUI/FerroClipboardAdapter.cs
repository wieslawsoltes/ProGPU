using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

/// <summary>
/// <see cref="IProGpuClipboard"/> adapter backed by a FerroUI <see cref="FerroEventLoop"/>.
/// </summary>
public sealed class FerroClipboardAdapter : IProGpuClipboard
{
    private readonly FerroEventLoop _eventLoop;

    internal FerroClipboardAdapter(FerroEventLoop eventLoop)
    {
        ArgumentNullException.ThrowIfNull(eventLoop);
        _eventLoop = eventLoop;
    }

    public string GetText() => _eventLoop.GetClipboardText();

    public void SetText(string text) => _eventLoop.SetClipboardText((text ?? string.Empty).AsSpan());

    public bool TryGetText(out string text)
    {
        try
        {
            text = _eventLoop.GetClipboardText();
            return true;
        }
        catch (FerroHostException)
        {
            text = string.Empty;
            return false;
        }
    }
}
