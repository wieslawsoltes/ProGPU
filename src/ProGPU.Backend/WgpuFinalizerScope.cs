namespace ProGPU.Backend;

/// <summary>
/// Tracks an active synchronous finalizer call chain on the current thread so
/// nested GPU resource disposals use queue-only retirement instead of acquiring
/// <see cref="WgpuContext.RenderLock"/>.
/// </summary>
internal static class WgpuFinalizerScope
{
    [ThreadStatic]
    private static int s_depth;

    internal static bool IsActive => s_depth > 0;

    internal static Scope Enter() => new(entered: true);

    internal readonly struct Scope : IDisposable
    {
        private readonly bool _entered;

        internal Scope(bool entered)
        {
            _entered = entered;
            if (entered)
            {
                s_depth++;
            }
        }

        public void Dispose()
        {
            if (_entered)
            {
                s_depth--;
            }
        }
    }
}
