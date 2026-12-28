namespace Windows.Graphics.Effects;

/// <summary>
/// Marker interface representing a source input to a graphics effect pipeline.
/// </summary>
public interface IGraphicsEffectSource
{
}

/// <summary>
/// Cross-platform projection of the WinRT graphics effect metadata interface.
/// </summary>
public interface IGraphicsEffect : IGraphicsEffectSource
{
    string Name { get; set; }
}
