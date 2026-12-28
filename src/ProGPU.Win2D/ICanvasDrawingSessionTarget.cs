using System.Numerics;
using ProGPU.Scene;

namespace Microsoft.Graphics.Canvas;

internal interface ICanvasDrawingSessionTarget : ICanvasResourceCreator
{
    float Dpi { get; }

    Windows.Foundation.Rect DrawingBounds { get; }

    void ValidateClear();

    void Commit(
        GpuPicture sessionPicture,
        bool hasClear,
        Vector4 clearColor);

    void EndSession();
}
