using System.Collections.Generic;

namespace Microsoft.Graphics.Canvas.Text;

public sealed class CanvasTypography : IDisposable
{
    private readonly List<CanvasTypographyFeature> _features = new();
    private bool _isDisposed;

    public void AddFeature(CanvasTypographyFeature feature)
    {
        ThrowIfDisposed();
        _features.Add(feature);
    }

    public void AddFeature(CanvasTypographyFeatureName name, uint parameter)
    {
        ThrowIfDisposed();
        _features.Add(new CanvasTypographyFeature(name, parameter));
    }

    public CanvasTypographyFeature[] GetFeatures()
    {
        ThrowIfDisposed();
        return _features.ToArray();
    }

    public void Dispose()
    {
        _isDisposed = true;
        _features.Clear();
        GC.SuppressFinalize(this);
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasTypography));
        }
    }
}

public sealed class CanvasTextRenderingParameters : IDisposable
{
    private bool _isDisposed;

    public CanvasTextRenderingParameters(
        CanvasTextRenderingMode textRenderingMode,
        CanvasTextGridFit gridFit)
    {
        if (!Enum.IsDefined(textRenderingMode))
        {
            throw new ArgumentOutOfRangeException(nameof(textRenderingMode));
        }
        if (!Enum.IsDefined(gridFit))
        {
            throw new ArgumentOutOfRangeException(nameof(gridFit));
        }

        RenderingMode = textRenderingMode;
        GridFit = gridFit;
    }

    public CanvasTextRenderingMode RenderingMode { get; }

    public CanvasTextGridFit GridFit { get; }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasTextRenderingParameters));
        }
    }
}

public sealed class CanvasNumberSubstitution : IDisposable
{
    private bool _isDisposed;

    public CanvasNumberSubstitution(CanvasNumberSubstitutionMethod method)
        : this(method, string.Empty, ignoreEnvironmentOverrides: false)
    {
    }

    public CanvasNumberSubstitution(
        CanvasNumberSubstitutionMethod method,
        string localeName,
        bool ignoreEnvironmentOverrides)
    {
        if (!Enum.IsDefined(method))
        {
            throw new ArgumentOutOfRangeException(nameof(method));
        }

        Method = method;
        LocaleName = localeName ?? string.Empty;
        IgnoreEnvironmentOverrides = ignoreEnvironmentOverrides;
    }

    public CanvasNumberSubstitutionMethod Method { get; }

    public string LocaleName { get; }

    public bool IgnoreEnvironmentOverrides { get; }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasNumberSubstitution));
        }
    }
}
