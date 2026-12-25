using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.Storage.Streams;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Svg;

public enum CanvasSvgLengthUnits
{
    Number = 0,
    Percentage = 1
}

public enum CanvasSvgPaintType
{
    None = 0,
    Color = 1,
    CurrentColor = 2,
    Uri = 3,
    UriThenNone = 4,
    UriThenColor = 5,
    UriThenCurrentColor = 6
}

public enum CanvasSvgPathCommand
{
    ClosePath = 0,
    MoveAbsolute = 1,
    MoveRelative = 2,
    LineAbsolute = 3,
    LineRelative = 4,
    CubicAbsolute = 5,
    CubicRelative = 6,
    QuadraticAbsolute = 7,
    QuadraticRelative = 8,
    ArcAbsolute = 9,
    ArcRelative = 10,
    HorizontalAbsolute = 11,
    HorizontalRelative = 12,
    VerticalAbsolute = 13,
    VerticalRelative = 14,
    CubicSmoothAbsolute = 15,
    CubicSmoothRelative = 16,
    QuadraticSmoothAbsolute = 17,
    QuadraticSmoothRelative = 18
}

public enum CanvasSvgDisplay
{
    Inline = 0,
    None = 1
}

public enum CanvasSvgVisibility
{
    Visible = 0,
    Hidden = 1
}

public enum CanvasSvgFillRule
{
    NonZero = 0,
    EvenOdd = 1
}

public enum CanvasSvgLineCap
{
    Flat = 0,
    Square = 1,
    Round = 2
}

public enum CanvasSvgLineJoin
{
    Bevel = 0,
    Miter = 1,
    Round = 2
}

public interface ICanvasSvgElement : IDisposable
{
    CanvasSvgDocument ContainingDocument { get; }
    CanvasSvgNamedElement? Parent { get; }
}

public interface ICanvasSvgAttribute : IDisposable
{
    CanvasDevice Device { get; }
    ICanvasSvgAttribute Clone();
    CanvasSvgNamedElement? GetElement();
}

public class CanvasSvgAttribute : ICanvasSvgAttribute
{
    protected bool _isDisposed;

    internal CanvasSvgAttribute(CanvasDevice device, string serializedValue)
    {
        Device = device;
        SerializedValue = serializedValue;
    }

    public CanvasDevice Device { get; }
    internal string SerializedValue { get; set; }
    internal CanvasSvgNamedElement? Owner { get; set; }

    public virtual ICanvasSvgAttribute Clone() => new CanvasSvgAttribute(Device, SerializedValue);
    public CanvasSvgNamedElement? GetElement() => Owner;
    public void Dispose() => _isDisposed = true;
}

public sealed class CanvasSvgPaintAttribute : CanvasSvgAttribute
{
    internal CanvasSvgPaintAttribute(
        CanvasDevice device,
        CanvasSvgPaintType paintType,
        Color color,
        string id)
        : base(device, Serialize(paintType, color, id))
    {
        PaintType = paintType;
        Color = color;
        Id = id ?? string.Empty;
    }

    public CanvasSvgPaintType PaintType { get; set; }
    public Color Color { get; set; }
    public string Id { get; set; }

    public override ICanvasSvgAttribute Clone() =>
        new CanvasSvgPaintAttribute(Device, PaintType, Color, Id);

    internal string ToSvgString() => Serialize(PaintType, Color, Id);

    private static string Serialize(CanvasSvgPaintType type, Color c, string id) => type switch
    {
        CanvasSvgPaintType.None => "none",
        CanvasSvgPaintType.CurrentColor => "currentColor",
        CanvasSvgPaintType.Color => $"#{c.R:X2}{c.G:X2}{c.B:X2}",
        CanvasSvgPaintType.Uri => $"url({id})",
        CanvasSvgPaintType.UriThenNone => $"url({id}) none",
        CanvasSvgPaintType.UriThenColor => $"url({id}) #{c.R:X2}{c.G:X2}{c.B:X2}",
        CanvasSvgPaintType.UriThenCurrentColor => $"url({id}) currentColor",
        _ => "none"
    };
}

public sealed class CanvasSvgPathAttribute : CanvasSvgAttribute
{
    private readonly List<CanvasSvgPathCommand> _commands;
    private readonly List<float> _segmentData;

    internal CanvasSvgPathAttribute(
        CanvasDevice device,
        float[] segmentData,
        CanvasSvgPathCommand[] commands)
        : base(device, string.Empty)
    {
        _segmentData = new List<float>(segmentData);
        _commands = new List<CanvasSvgPathCommand>(commands);
    }

    public CanvasSvgPathCommand[] Commands => _commands.ToArray();
    public float[] SegmentData => _segmentData.ToArray();

    public CanvasGeometry CreatePathGeometry() =>
        CanvasSvgRenderer.BuildPathGeometryFromCommands(Device, _commands, _segmentData, CanvasFilledRegionDetermination.Winding);

    public override ICanvasSvgAttribute Clone() =>
        new CanvasSvgPathAttribute(Device, _segmentData.ToArray(), _commands.ToArray());
}

public sealed class CanvasSvgPointsAttribute : CanvasSvgAttribute
{
    private readonly List<Vector2> _points;

    internal CanvasSvgPointsAttribute(CanvasDevice device, Vector2[] points)
        : base(device, string.Empty)
    {
        _points = new List<Vector2>(points);
    }

    public Vector2[] Points => _points.ToArray();

    public override ICanvasSvgAttribute Clone() =>
        new CanvasSvgPointsAttribute(Device, _points.ToArray());
}

public sealed class CanvasSvgStrokeDashArrayAttribute : CanvasSvgAttribute
{
    private readonly List<float> _dashes;
    private readonly List<CanvasSvgLengthUnits> _units;

    internal CanvasSvgStrokeDashArrayAttribute(
        CanvasDevice device,
        float[] dashes,
        CanvasSvgLengthUnits[] units)
        : base(device, string.Empty)
    {
        _dashes = new List<float>(dashes);
        _units = new List<CanvasSvgLengthUnits>(units);
    }

    public float[] GetDashes() => _dashes.ToArray();
    public CanvasSvgLengthUnits[] GetUnits() => _units.ToArray();

    public override ICanvasSvgAttribute Clone() =>
        new CanvasSvgStrokeDashArrayAttribute(Device, _dashes.ToArray(), _units.ToArray());
}

public sealed class CanvasSvgTextElement : ICanvasSvgElement
{
    internal CanvasSvgTextElement(CanvasSvgDocument doc, string text)
    {
        ContainingDocument = doc;
        Value = text ?? string.Empty;
    }

    public CanvasSvgDocument ContainingDocument { get; }
    public CanvasSvgNamedElement? Parent { get; internal set; }
    public string Value { get; set; }
    public void Dispose() { }
}

public sealed class CanvasSvgNamedElement : ICanvasSvgElement
{
    private readonly List<ICanvasSvgElement> _children = new();
    private readonly Dictionary<string, string> _stringAttributes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ICanvasSvgAttribute> _typedAttributes = new(StringComparer.Ordinal);

    internal CanvasSvgNamedElement(CanvasSvgDocument doc, string tagName)
    {
        ContainingDocument = doc;
        Tag = tagName;
    }

    public CanvasSvgDocument ContainingDocument { get; }
    public CanvasSvgNamedElement? Parent { get; internal set; }
    public string Tag { get; }
    public bool HasChildren => _children.Count > 0;
    public ICanvasSvgElement? FirstChild => _children.Count > 0 ? _children[0] : null;
    public ICanvasSvgElement? LastChild => _children.Count > 0 ? _children[^1] : null;
    public IReadOnlyList<ICanvasSvgElement> Children => _children;
    public string[] SpecifiedAttributes => _stringAttributes.Keys.ToArray();

    public void AppendChild(ICanvasSvgElement newChild)
    {
        ArgumentNullException.ThrowIfNull(newChild);
        if (newChild is CanvasSvgNamedElement named)
        {
            named.Parent?.RemoveChild(named);
            named.Parent = this;
        }
        else if (newChild is CanvasSvgTextElement text)
        {
            text.Parent?.RemoveChild(text);
            text.Parent = this;
        }
        _children.Add(newChild);
    }

    public void RemoveChild(ICanvasSvgElement oldChild)
    {
        if (_children.Remove(oldChild))
        {
            if (oldChild is CanvasSvgNamedElement named) named.Parent = null;
            else if (oldChild is CanvasSvgTextElement text) text.Parent = null;
        }
    }

    public bool IsAttributeSpecified(string attributeName) =>
        _stringAttributes.ContainsKey(attributeName) || _typedAttributes.ContainsKey(attributeName);

    public void RemoveAttribute(string attributeName)
    {
        _stringAttributes.Remove(attributeName);
        _typedAttributes.Remove(attributeName);
    }

    public string GetStringAttribute(string attributeName) =>
        _stringAttributes.TryGetValue(attributeName, out string? v) ? v : string.Empty;

    public void SetStringAttribute(string attributeName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeName);
        _stringAttributes[attributeName] = value ?? string.Empty;
        _typedAttributes.Remove(attributeName);
    }

    public float GetFloatAttribute(string attributeName) =>
        float.TryParse(GetStringAttribute(attributeName), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

    public void SetFloatAttribute(string attributeName, float value) =>
        SetStringAttribute(attributeName, value.ToString(CultureInfo.InvariantCulture));

    public Color GetColorAttribute(string attributeName) =>
        CanvasSvgRenderer.ParseColor(GetStringAttribute(attributeName), Color.FromArgb(255, 0, 0, 0));

    public void SetColorAttribute(string attributeName, Color value) =>
        SetStringAttribute(attributeName, $"#{value.R:X2}{value.G:X2}{value.B:X2}");

    public float GetLengthAttribute(string attributeName, out CanvasSvgLengthUnits units)
    {
        string raw = GetStringAttribute(attributeName).Trim();
        if (raw.EndsWith("%", StringComparison.Ordinal))
        {
            units = CanvasSvgLengthUnits.Percentage;
            float.TryParse(raw[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float pct);
            return pct;
        }
        units = CanvasSvgLengthUnits.Number;
        float.TryParse(raw.Replace("px", "", StringComparison.OrdinalIgnoreCase), NumberStyles.Float, CultureInfo.InvariantCulture, out float num);
        return num;
    }

    public void SetLengthAttribute(string attributeName, float value, CanvasSvgLengthUnits units)
    {
        string suffix = units == CanvasSvgLengthUnits.Percentage ? "%" : string.Empty;
        SetStringAttribute(attributeName, value.ToString(CultureInfo.InvariantCulture) + suffix);
    }

    public Rect GetRectangleAttribute(string attributeName)
    {
        float[] nums = CanvasSvgRenderer.ParseNumbers(GetStringAttribute(attributeName));
        return nums.Length >= 4 ? new Rect(nums[0], nums[1], nums[2], nums[3]) : Rect.Empty;
    }

    public void SetRectangleAttribute(string attributeName, Rect value) =>
        SetStringAttribute(attributeName, string.Format(
            CultureInfo.InvariantCulture, "{0} {1} {2} {3}", value.X, value.Y, value.Width, value.Height));

    public Matrix3x2 GetTransformAttribute(string attributeName) =>
        CanvasSvgRenderer.ParseTransform(GetStringAttribute(attributeName));

    public void SetTransformAttribute(string attributeName, Matrix3x2 value) =>
        SetStringAttribute(attributeName, string.Format(
            CultureInfo.InvariantCulture,
            "matrix({0} {1} {2} {3} {4} {5})",
            value.M11, value.M12, value.M21, value.M22, value.M31, value.M32));

    public string GetIdAttribute(string attributeName) => GetStringAttribute(attributeName);
    public void SetIdAttribute(string attributeName, string value) => SetStringAttribute(attributeName, value);

    public ICanvasSvgAttribute GetAttribute(string attributeName)
    {
        if (_typedAttributes.TryGetValue(attributeName, out ICanvasSvgAttribute? attr))
        {
            return attr;
        }
        return new CanvasSvgAttribute(ContainingDocument.Device, GetStringAttribute(attributeName)) { Owner = this };
    }

    public void SetAttribute(string attributeName, ICanvasSvgAttribute value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeName);
        ArgumentNullException.ThrowIfNull(value);
        _typedAttributes[attributeName] = value;
        if (value is CanvasSvgPaintAttribute paint)
        {
            _stringAttributes[attributeName] = paint.ToSvgString();
        }
        else if (value is CanvasSvgAttribute baseAttr)
        {
            _stringAttributes[attributeName] = baseAttr.SerializedValue;
        }
    }

    public CanvasSvgNamedElement CreateAndAppendNamedChildElement(string elementName)
    {
        var child = new CanvasSvgNamedElement(ContainingDocument, elementName);
        AppendChild(child);
        return child;
    }

    public CanvasSvgTextElement CreateAndAppendTextChildElement(string textContent)
    {
        var child = new CanvasSvgTextElement(ContainingDocument, textContent);
        AppendChild(child);
        return child;
    }

    internal XElement ToXElement(XNamespace ns)
    {
        var el = new XElement(ns + Tag);
        foreach (var kv in _stringAttributes)
        {
            el.SetAttributeValue(kv.Key, kv.Value);
        }
        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i] is CanvasSvgNamedElement named)
            {
                el.Add(named.ToXElement(ns));
            }
            else if (_children[i] is CanvasSvgTextElement text)
            {
                el.Add(new XText(text.Value));
            }
        }
        return el;
    }

    public void Dispose() { }
}

/// <summary>
/// Cross-platform Win2D SVG DOM and vector renderer supporting XML round-tripping
/// and direct WebGPU rendering via <see cref="CanvasDrawingSession.DrawSvg"/>.
/// </summary>
public sealed class CanvasSvgDocument : IDisposable
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private bool _isDisposed;

    public CanvasSvgDocument(ICanvasResourceCreator resourceCreator)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        Device = resourceCreator.Device ??
            throw new ArgumentException("Resource creator has no CanvasDevice.", nameof(resourceCreator));
        Root = new CanvasSvgNamedElement(this, "svg");
    }

    public CanvasDevice Device { get; }
    public CanvasSvgNamedElement Root { get; set; }
    public bool IsDisposed => _isDisposed;

    public static CanvasSvgDocument LoadFromXml(
        ICanvasResourceCreator resourceCreator,
        string xmlString)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlString);
        var doc = new CanvasSvgDocument(resourceCreator);
        XDocument xdoc = XDocument.Parse(xmlString);
        if (xdoc.Root is null)
        {
            throw new InvalidDataException("SVG XML does not contain a root element.");
        }
        doc.Root = BuildElement(doc, xdoc.Root);
        return doc;
    }

    public static Task<CanvasSvgDocument> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        string xml = reader.ReadToEnd();
        return Task.FromResult(LoadFromXml(resourceCreator, xml));
    }

    public static Task<CanvasSvgDocument> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return LoadAsync(resourceCreator, stream.AsStream());
    }

    public string GetXml()
    {
        ThrowIfDisposed();
        return Root.ToXElement(SvgNs).ToString(SaveOptions.DisableFormatting);
    }

    public Task SaveAsync(Stream stream)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(stream);
        byte[] utf8 = Encoding.UTF8.GetBytes(GetXml());
        stream.Write(utf8, 0, utf8.Length);
        return Task.CompletedTask;
    }

    public Task SaveAsync(IRandomAccessStream stream)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(stream);
        return SaveAsync(stream.AsStream());
    }

    public CanvasSvgNamedElement? FindElementById(string id)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(id)) return null;
        return FindByIdRecursive(Root, id);
    }

    public CanvasSvgNamedElement LoadElementFromXml(string xmlString)
    {
        ThrowIfDisposed();
        XElement el = XElement.Parse(xmlString);
        return BuildElement(this, el);
    }

    public CanvasSvgPaintAttribute CreatePaintAttribute(
        CanvasSvgPaintType paintType,
        Color color,
        string id)
    {
        ThrowIfDisposed();
        return new CanvasSvgPaintAttribute(Device, paintType, color, id);
    }

    public CanvasSvgPathAttribute CreatePathAttribute(
        float[] segmentData,
        CanvasSvgPathCommand[] commands)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(segmentData);
        ArgumentNullException.ThrowIfNull(commands);
        return new CanvasSvgPathAttribute(Device, segmentData, commands);
    }

    public CanvasSvgPointsAttribute CreatePointsAttribute(Vector2[] points)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(points);
        return new CanvasSvgPointsAttribute(Device, points);
    }

    public CanvasSvgStrokeDashArrayAttribute CreateStrokeDashArrayAttribute(
        float[] dashes,
        CanvasSvgLengthUnits[] units)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(dashes);
        ArgumentNullException.ThrowIfNull(units);
        return new CanvasSvgStrokeDashArrayAttribute(Device, dashes, units);
    }

    public void Dispose() => _isDisposed = true;

    internal void Render(CanvasDrawingSession session, Size viewportSize)
    {
        ThrowIfDisposed();
        CanvasSvgRenderer.RenderDocument(this, session, viewportSize);
    }

    private static CanvasSvgNamedElement BuildElement(CanvasSvgDocument doc, XElement xel)
    {
        var el = new CanvasSvgNamedElement(doc, xel.Name.LocalName);
        foreach (XAttribute attr in xel.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            el.SetStringAttribute(attr.Name.LocalName, attr.Value);
        }
        foreach (XNode node in xel.Nodes())
        {
            if (node is XElement childEl)
            {
                el.AppendChild(BuildElement(doc, childEl));
            }
            else if (node is XText text && !string.IsNullOrEmpty(text.Value))
            {
                el.AppendChild(new CanvasSvgTextElement(doc, text.Value));
            }
        }
        return el;
    }

    private static CanvasSvgNamedElement? FindByIdRecursive(CanvasSvgNamedElement node, string id)
    {
        if (string.Equals(node.GetStringAttribute("id"), id, StringComparison.Ordinal))
        {
            return node;
        }
        for (int i = 0; i < node.Children.Count; i++)
        {
            if (node.Children[i] is CanvasSvgNamedElement child)
            {
                CanvasSvgNamedElement? found = FindByIdRecursive(child, id);
                if (found is not null) return found;
            }
        }
        return null;
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(CanvasSvgDocument));
    }
}

internal static class CanvasSvgRenderer
{
    private readonly record struct InheritedStyle(
        Color? Fill,
        Color? Stroke,
        float StrokeWidth,
        float Opacity,
        float FillOpacity,
        float StrokeOpacity,
        CanvasFilledRegionDetermination FillRule,
        Color CurrentColor);

    public static void RenderDocument(
        CanvasSvgDocument doc,
        CanvasDrawingSession session,
        Size viewportSize)
    {
        Matrix3x2 saved = session.Transform;
        try
        {
            Matrix3x2 rootTransform = Matrix3x2.Identity;
            if (doc.Root.IsAttributeSpecified("viewBox"))
            {
                Rect vb = doc.Root.GetRectangleAttribute("viewBox");
                if (vb.Width > 0d && vb.Height > 0d && viewportSize.Width > 0d && viewportSize.Height > 0d)
                {
                    float sx = (float)(viewportSize.Width / vb.Width);
                    float sy = (float)(viewportSize.Height / vb.Height);
                    float scale = MathF.Min(sx, sy);
                    rootTransform =
                        Matrix3x2.CreateTranslation(-(float)vb.X, -(float)vb.Y) *
                        Matrix3x2.CreateScale(scale, scale);
                }
            }

            session.Transform = rootTransform * saved;
            var defaultStyle = new InheritedStyle(
                Fill: Color.FromArgb(255, 0, 0, 0),
                Stroke: null,
                StrokeWidth: 1f,
                Opacity: 1f,
                FillOpacity: 1f,
                StrokeOpacity: 1f,
                FillRule: CanvasFilledRegionDetermination.Winding,
                CurrentColor: Color.FromArgb(255, 0, 0, 0));

            RenderElement(doc.Root, session, defaultStyle);
        }
        finally
        {
            session.Transform = saved;
        }
    }

    private static void RenderElement(
        CanvasSvgNamedElement el,
        CanvasDrawingSession session,
        InheritedStyle parentStyle)
    {
        if (string.Equals(el.GetStringAttribute("display"), "none", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(el.GetStringAttribute("visibility"), "hidden", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        InheritedStyle style = ResolveStyle(el, parentStyle);
        Matrix3x2 prevTransform = session.Transform;
        if (el.IsAttributeSpecified("transform"))
        {
            session.Transform = ParseTransform(el.GetStringAttribute("transform")) * prevTransform;
        }

        try
        {
            string tag = el.Tag.ToLowerInvariant();
            switch (tag)
            {
                case "svg":
                case "g":
                    for (int i = 0; i < el.Children.Count; i++)
                    {
                        if (el.Children[i] is CanvasSvgNamedElement child)
                        {
                            RenderElement(child, session, style);
                        }
                    }
                    break;

                case "rect":
                    RenderRect(el, session, style);
                    break;

                case "circle":
                    RenderCircle(el, session, style);
                    break;

                case "ellipse":
                    RenderEllipse(el, session, style);
                    break;

                case "line":
                    RenderLine(el, session, style);
                    break;

                case "polyline":
                    RenderPoly(el, session, style, closed: false);
                    break;

                case "polygon":
                    RenderPoly(el, session, style, closed: true);
                    break;

                case "path":
                    RenderPath(el, session, style);
                    break;

                case "text":
                    RenderText(el, session, style);
                    break;
            }
        }
        finally
        {
            session.Transform = prevTransform;
        }
    }

    private static void RenderRect(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        float x = el.GetFloatAttribute("x");
        float y = el.GetFloatAttribute("y");
        float w = el.GetFloatAttribute("width");
        float h = el.GetFloatAttribute("height");
        if (w <= 0f || h <= 0f) return;
        float rx = el.GetFloatAttribute("rx");
        float ry = el.IsAttributeSpecified("ry") ? el.GetFloatAttribute("ry") : rx;
        if (style.Fill is Color fill)
        {
            Color c = ApplyAlpha(fill, style.Opacity * style.FillOpacity);
            if (rx > 0f || ry > 0f) session.FillRoundedRectangle(x, y, w, h, rx, ry, c);
            else session.FillRectangle(x, y, w, h, c);
        }
        if (style.Stroke is Color stroke && style.StrokeWidth > 0f)
        {
            Color c = ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity);
            if (rx > 0f || ry > 0f) session.DrawRoundedRectangle(x, y, w, h, rx, ry, c, style.StrokeWidth);
            else session.DrawRectangle(x, y, w, h, c, style.StrokeWidth);
        }
    }

    private static void RenderCircle(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        float cx = el.GetFloatAttribute("cx");
        float cy = el.GetFloatAttribute("cy");
        float r = el.GetFloatAttribute("r");
        if (r <= 0f) return;
        if (style.Fill is Color fill) session.FillCircle(cx, cy, r, ApplyAlpha(fill, style.Opacity * style.FillOpacity));
        if (style.Stroke is Color stroke && style.StrokeWidth > 0f)
            session.DrawCircle(cx, cy, r, ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity), style.StrokeWidth);
    }

    private static void RenderEllipse(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        float cx = el.GetFloatAttribute("cx");
        float cy = el.GetFloatAttribute("cy");
        float rx = el.GetFloatAttribute("rx");
        float ry = el.GetFloatAttribute("ry");
        if (rx <= 0f || ry <= 0f) return;
        if (style.Fill is Color fill) session.FillEllipse(cx, cy, rx, ry, ApplyAlpha(fill, style.Opacity * style.FillOpacity));
        if (style.Stroke is Color stroke && style.StrokeWidth > 0f)
            session.DrawEllipse(cx, cy, rx, ry, ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity), style.StrokeWidth);
    }

    private static void RenderLine(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        if (style.Stroke is not Color stroke || style.StrokeWidth <= 0f) return;
        float x1 = el.GetFloatAttribute("x1");
        float y1 = el.GetFloatAttribute("y1");
        float x2 = el.GetFloatAttribute("x2");
        float y2 = el.GetFloatAttribute("y2");
        session.DrawLine(x1, y1, x2, y2, ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity), style.StrokeWidth);
    }

    private static void RenderPoly(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style, bool closed)
    {
        float[] nums = ParseNumbers(el.GetStringAttribute("points"));
        if (nums.Length < 4) return;
        using var builder = new CanvasPathBuilder(session);
        builder.SetFilledRegionDetermination(style.FillRule);
        builder.BeginFigure(nums[0], nums[1]);
        for (int i = 2; i + 1 < nums.Length; i += 2)
        {
            builder.AddLine(nums[i], nums[i + 1]);
        }
        builder.EndFigure(closed ? CanvasFigureLoop.Closed : CanvasFigureLoop.Open);
        using CanvasGeometry geom = CanvasGeometry.CreatePath(builder);
        if (style.Fill is Color fill) session.FillGeometry(geom, ApplyAlpha(fill, style.Opacity * style.FillOpacity));
        if (style.Stroke is Color stroke && style.StrokeWidth > 0f)
            session.DrawGeometry(geom, ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity), style.StrokeWidth);
    }

    private static void RenderPath(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        string d = el.GetStringAttribute("d");
        if (string.IsNullOrWhiteSpace(d)) return;
        using CanvasGeometry geom = ParseSvgPath(session, d, style.FillRule);
        if (style.Fill is Color fill) session.FillGeometry(geom, ApplyAlpha(fill, style.Opacity * style.FillOpacity));
        if (style.Stroke is Color stroke && style.StrokeWidth > 0f)
            session.DrawGeometry(geom, ApplyAlpha(stroke, style.Opacity * style.StrokeOpacity), style.StrokeWidth);
    }

    private static void RenderText(CanvasSvgNamedElement el, CanvasDrawingSession session, InheritedStyle style)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < el.Children.Count; i++)
        {
            if (el.Children[i] is CanvasSvgTextElement t) sb.Append(t.Value);
        }
        string text = sb.ToString();
        if (string.IsNullOrEmpty(text) || style.Fill is not Color fill) return;
        float x = el.GetFloatAttribute("x");
        float y = el.GetFloatAttribute("y");
        float fontSize = el.IsAttributeSpecified("font-size") ? MathF.Max(1f, el.GetFloatAttribute("font-size")) : 16f;
        using var fmt = new CanvasTextFormat { FontSize = fontSize };
        session.DrawText(text, x, MathF.Max(0f, y - fontSize * 0.8f), ApplyAlpha(fill, style.Opacity * style.FillOpacity), fmt);
    }

    private static InheritedStyle ResolveStyle(CanvasSvgNamedElement el, InheritedStyle parent)
    {
        Color currentColor = el.IsAttributeSpecified("color")
            ? ParseColor(el.GetStringAttribute("color"), parent.CurrentColor)
            : parent.CurrentColor;
        Color? fill = el.IsAttributeSpecified("fill")
            ? ParsePaint(el.GetStringAttribute("fill"), currentColor)
            : parent.Fill;
        Color? stroke = el.IsAttributeSpecified("stroke")
            ? ParsePaint(el.GetStringAttribute("stroke"), currentColor)
            : parent.Stroke;
        float strokeWidth = el.IsAttributeSpecified("stroke-width")
            ? MathF.Max(0f, el.GetFloatAttribute("stroke-width"))
            : parent.StrokeWidth;
        float opacity = el.IsAttributeSpecified("opacity")
            ? parent.Opacity * Math.Clamp(el.GetFloatAttribute("opacity"), 0f, 1f)
            : parent.Opacity;
        float fillOpacity = el.IsAttributeSpecified("fill-opacity")
            ? Math.Clamp(el.GetFloatAttribute("fill-opacity"), 0f, 1f)
            : parent.FillOpacity;
        float strokeOpacity = el.IsAttributeSpecified("stroke-opacity")
            ? Math.Clamp(el.GetFloatAttribute("stroke-opacity"), 0f, 1f)
            : parent.StrokeOpacity;
        CanvasFilledRegionDetermination fillRule = el.IsAttributeSpecified("fill-rule")
            ? (string.Equals(el.GetStringAttribute("fill-rule"), "evenodd", StringComparison.OrdinalIgnoreCase)
                ? CanvasFilledRegionDetermination.Alternate
                : CanvasFilledRegionDetermination.Winding)
            : parent.FillRule;

        return new InheritedStyle(fill, stroke, strokeWidth, opacity, fillOpacity, strokeOpacity, fillRule, currentColor);
    }

    private static Color ApplyAlpha(Color c, float factor) =>
        Color.FromArgb((byte)Math.Clamp((int)MathF.Round(c.A * factor), 0, 255), c.R, c.G, c.B);

    private static Color? ParsePaint(string raw, Color currentColor)
    {
        string s = raw.Trim();
        if (string.IsNullOrEmpty(s) || s.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        if (s.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) return currentColor;
        return ParseColor(s, currentColor);
    }

    public static Color ParseColor(string raw, Color fallback)
    {
        string s = raw.Trim();
        if (s.StartsWith("#", StringComparison.Ordinal))
        {
            string hex = s[1..];
            if (hex.Length == 3 &&
                byte.TryParse($"{hex[0]}{hex[0]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r3) &&
                byte.TryParse($"{hex[1]}{hex[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g3) &&
                byte.TryParse($"{hex[2]}{hex[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b3))
            {
                return Color.FromArgb(255, r3, g3, b3);
            }
            if (hex.Length == 6 &&
                byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r6) &&
                byte.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g6) &&
                byte.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b6))
            {
                return Color.FromArgb(255, r6, g6, b6);
            }
            if (hex.Length == 8 &&
                byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r8) &&
                byte.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g8) &&
                byte.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b8) &&
                byte.TryParse(hex[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a8))
            {
                return Color.FromArgb(a8, r8, g8, b8);
            }
        }
        if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
        {
            float[] nums = ParseNumbers(s);
            if (nums.Length >= 3)
            {
                byte r = (byte)Math.Clamp((int)MathF.Round(nums[0]), 0, 255);
                byte g = (byte)Math.Clamp((int)MathF.Round(nums[1]), 0, 255);
                byte b = (byte)Math.Clamp((int)MathF.Round(nums[2]), 0, 255);
                byte a = nums.Length >= 4 ? (byte)Math.Clamp((int)MathF.Round(nums[3] <= 1f ? nums[3] * 255f : nums[3]), 0, 255) : (byte)255;
                return Color.FromArgb(a, r, g, b);
            }
        }
        return s.ToLowerInvariant() switch
        {
            "black" => Color.FromArgb(255, 0, 0, 0),
            "white" => Color.FromArgb(255, 255, 255, 255),
            "red" => Color.FromArgb(255, 255, 0, 0),
            "lime" => Color.FromArgb(255, 0, 255, 0),
            "green" => Color.FromArgb(255, 0, 128, 0),
            "blue" => Color.FromArgb(255, 0, 0, 255),
            "yellow" => Color.FromArgb(255, 255, 255, 0),
            "cyan" or "aqua" => Color.FromArgb(255, 0, 255, 255),
            "magenta" or "fuchsia" => Color.FromArgb(255, 255, 0, 255),
            "gray" or "grey" => Color.FromArgb(255, 128, 128, 128),
            "orange" => Color.FromArgb(255, 255, 165, 0),
            "purple" => Color.FromArgb(255, 128, 0, 128),
            "transparent" => Color.FromArgb(0, 0, 0, 0),
            _ => fallback
        };
    }

    public static Matrix3x2 ParseTransform(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Matrix3x2.Identity;
        Matrix3x2 result = Matrix3x2.Identity;
        int pos = 0;
        while (pos < raw.Length)
        {
            int open = raw.IndexOf('(', pos);
            if (open < 0) break;
            int close = raw.IndexOf(')', open + 1);
            if (close < 0) break;
            string name = raw[pos..open].Trim().TrimStart(',').Trim().ToLowerInvariant();
            float[] args = ParseNumbers(raw[(open + 1)..close]);
            Matrix3x2 step = name switch
            {
                "translate" when args.Length >= 1 =>
                    Matrix3x2.CreateTranslation(args[0], args.Length >= 2 ? args[1] : 0f),
                "scale" when args.Length >= 1 =>
                    Matrix3x2.CreateScale(args[0], args.Length >= 2 ? args[1] : args[0]),
                "rotate" when args.Length >= 1 =>
                    args.Length >= 3
                        ? Matrix3x2.CreateRotation(args[0] * MathF.PI / 180f, new Vector2(args[1], args[2]))
                        : Matrix3x2.CreateRotation(args[0] * MathF.PI / 180f),
                "matrix" when args.Length >= 6 =>
                    new Matrix3x2(args[0], args[1], args[2], args[3], args[4], args[5]),
                _ => Matrix3x2.Identity
            };
            result = step * result;
            pos = close + 1;
        }
        return result;
    }

    public static float[] ParseNumbers(string text)
    {
        var result = new List<float>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !(char.IsDigit(text[i]) || text[i] == '-' || text[i] == '+' || text[i] == '.'))
            {
                i++;
            }
            if (i >= text.Length) break;
            int start = i;
            if (text[i] == '-' || text[i] == '+') i++;
            bool hasDot = false;
            while (i < text.Length && (char.IsDigit(text[i]) || (text[i] == '.' && !hasDot)))
            {
                if (text[i] == '.') hasDot = true;
                i++;
            }
            if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                if (i < text.Length && (text[i] == '-' || text[i] == '+')) i++;
                while (i < text.Length && char.IsDigit(text[i])) i++;
            }
            if (float.TryParse(text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
            {
                result.Add(val);
            }
        }
        return result.ToArray();
    }

    public static CanvasGeometry BuildPathGeometryFromCommands(
        ICanvasResourceCreator creator,
        IReadOnlyList<CanvasSvgPathCommand> commands,
        IReadOnlyList<float> data,
        CanvasFilledRegionDetermination fillRule)
    {
        using var builder = new CanvasPathBuilder(creator);
        builder.SetFilledRegionDetermination(fillRule);
        int di = 0;
        Vector2 cur = Vector2.Zero;
        Vector2 start = Vector2.Zero;
        Vector2 lastCtrl = Vector2.Zero;
        bool inFigure = false;

        float Next() => di < data.Count ? data[di++] : 0f;

        for (int ci = 0; ci < commands.Count; ci++)
        {
            CanvasSvgPathCommand cmd = commands[ci];
            switch (cmd)
            {
                case CanvasSvgPathCommand.MoveAbsolute:
                case CanvasSvgPathCommand.MoveRelative:
                {
                    if (inFigure) builder.EndFigure(CanvasFigureLoop.Open);
                    float x = Next(), y = Next();
                    cur = cmd == CanvasSvgPathCommand.MoveRelative ? cur + new Vector2(x, y) : new Vector2(x, y);
                    start = cur;
                    lastCtrl = cur;
                    builder.BeginFigure(cur);
                    inFigure = true;
                    break;
                }
                case CanvasSvgPathCommand.LineAbsolute:
                case CanvasSvgPathCommand.LineRelative:
                {
                    float x = Next(), y = Next();
                    cur = cmd == CanvasSvgPathCommand.LineRelative ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (!inFigure) { builder.BeginFigure(cur); inFigure = true; start = cur; }
                    else builder.AddLine(cur);
                    lastCtrl = cur;
                    break;
                }
                case CanvasSvgPathCommand.HorizontalAbsolute:
                case CanvasSvgPathCommand.HorizontalRelative:
                {
                    float x = Next();
                    cur = new Vector2(cmd == CanvasSvgPathCommand.HorizontalRelative ? cur.X + x : x, cur.Y);
                    if (inFigure) builder.AddLine(cur);
                    lastCtrl = cur;
                    break;
                }
                case CanvasSvgPathCommand.VerticalAbsolute:
                case CanvasSvgPathCommand.VerticalRelative:
                {
                    float y = Next();
                    cur = new Vector2(cur.X, cmd == CanvasSvgPathCommand.VerticalRelative ? cur.Y + y : y);
                    if (inFigure) builder.AddLine(cur);
                    lastCtrl = cur;
                    break;
                }
                case CanvasSvgPathCommand.CubicAbsolute:
                case CanvasSvgPathCommand.CubicRelative:
                {
                    float x1 = Next(), y1 = Next(), x2 = Next(), y2 = Next(), x = Next(), y = Next();
                    bool rel = cmd == CanvasSvgPathCommand.CubicRelative;
                    Vector2 c1 = rel ? cur + new Vector2(x1, y1) : new Vector2(x1, y1);
                    Vector2 c2 = rel ? cur + new Vector2(x2, y2) : new Vector2(x2, y2);
                    Vector2 end = rel ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (inFigure) builder.AddCubicBezier(c1, c2, end);
                    lastCtrl = c2;
                    cur = end;
                    break;
                }
                case CanvasSvgPathCommand.CubicSmoothAbsolute:
                case CanvasSvgPathCommand.CubicSmoothRelative:
                {
                    float x2 = Next(), y2 = Next(), x = Next(), y = Next();
                    bool rel = cmd == CanvasSvgPathCommand.CubicSmoothRelative;
                    Vector2 c1 = cur * 2f - lastCtrl;
                    Vector2 c2 = rel ? cur + new Vector2(x2, y2) : new Vector2(x2, y2);
                    Vector2 end = rel ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (inFigure) builder.AddCubicBezier(c1, c2, end);
                    lastCtrl = c2;
                    cur = end;
                    break;
                }
                case CanvasSvgPathCommand.QuadraticAbsolute:
                case CanvasSvgPathCommand.QuadraticRelative:
                {
                    float x1 = Next(), y1 = Next(), x = Next(), y = Next();
                    bool rel = cmd == CanvasSvgPathCommand.QuadraticRelative;
                    Vector2 c1 = rel ? cur + new Vector2(x1, y1) : new Vector2(x1, y1);
                    Vector2 end = rel ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (inFigure) builder.AddQuadraticBezier(c1, end);
                    lastCtrl = c1;
                    cur = end;
                    break;
                }
                case CanvasSvgPathCommand.QuadraticSmoothAbsolute:
                case CanvasSvgPathCommand.QuadraticSmoothRelative:
                {
                    float x = Next(), y = Next();
                    Vector2 c1 = cur * 2f - lastCtrl;
                    Vector2 end = cmd == CanvasSvgPathCommand.QuadraticSmoothRelative ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (inFigure) builder.AddQuadraticBezier(c1, end);
                    lastCtrl = c1;
                    cur = end;
                    break;
                }
                case CanvasSvgPathCommand.ArcAbsolute:
                case CanvasSvgPathCommand.ArcRelative:
                {
                    float rx = Next(), ry = Next(), rot = Next(), large = Next(), sweep = Next(), x = Next(), y = Next();
                    Vector2 end = cmd == CanvasSvgPathCommand.ArcRelative ? cur + new Vector2(x, y) : new Vector2(x, y);
                    if (inFigure)
                    {
                        builder.AddArc(
                            end,
                            MathF.Abs(rx),
                            MathF.Abs(ry),
                            rot * MathF.PI / 180f,
                            sweep != 0f ? CanvasSweepDirection.Clockwise : CanvasSweepDirection.CounterClockwise,
                            large != 0f ? CanvasArcSize.Large : CanvasArcSize.Small);
                    }
                    cur = end;
                    lastCtrl = cur;
                    break;
                }
                case CanvasSvgPathCommand.ClosePath:
                {
                    if (inFigure)
                    {
                        builder.EndFigure(CanvasFigureLoop.Closed);
                        inFigure = false;
                        cur = start;
                        lastCtrl = cur;
                    }
                    break;
                }
            }
        }
        if (inFigure)
        {
            builder.EndFigure(CanvasFigureLoop.Open);
        }
        return CanvasGeometry.CreatePath(builder);
    }

    private static CanvasGeometry ParseSvgPath(
        ICanvasResourceCreator creator,
        string d,
        CanvasFilledRegionDetermination fillRule)
    {
        var cmds = new List<CanvasSvgPathCommand>();
        var nums = new List<float>();
        int i = 0;
        char currentCmd = '\0';

        while (i < d.Length)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            if (i >= d.Length) break;

            if (char.IsLetter(d[i]))
            {
                currentCmd = d[i++];
                if (currentCmd == 'Z' || currentCmd == 'z')
                {
                    cmds.Add(CanvasSvgPathCommand.ClosePath);
                    continue;
                }
            }

            int arity = currentCmd switch
            {
                'M' or 'm' or 'L' or 'l' or 'T' or 't' => 2,
                'H' or 'h' or 'V' or 'v' => 1,
                'C' or 'c' => 6,
                'S' or 's' or 'Q' or 'q' => 4,
                'A' or 'a' => 7,
                _ => 0
            };
            if (arity == 0) break;

            int parsed = 0;
            for (int k = 0; k < arity; k++)
            {
                if (!TryReadFloat(d, ref i, out float v)) break;
                nums.Add(v);
                parsed++;
            }
            if (parsed < arity) break;

            cmds.Add(MapCommand(currentCmd));
            if (currentCmd == 'M') currentCmd = 'L';
            else if (currentCmd == 'm') currentCmd = 'l';
        }

        return BuildPathGeometryFromCommands(creator, cmds, nums, fillRule);
    }

    private static CanvasSvgPathCommand MapCommand(char c) => c switch
    {
        'M' => CanvasSvgPathCommand.MoveAbsolute,
        'm' => CanvasSvgPathCommand.MoveRelative,
        'L' => CanvasSvgPathCommand.LineAbsolute,
        'l' => CanvasSvgPathCommand.LineRelative,
        'H' => CanvasSvgPathCommand.HorizontalAbsolute,
        'h' => CanvasSvgPathCommand.HorizontalRelative,
        'V' => CanvasSvgPathCommand.VerticalAbsolute,
        'v' => CanvasSvgPathCommand.VerticalRelative,
        'C' => CanvasSvgPathCommand.CubicAbsolute,
        'c' => CanvasSvgPathCommand.CubicRelative,
        'S' => CanvasSvgPathCommand.CubicSmoothAbsolute,
        's' => CanvasSvgPathCommand.CubicSmoothRelative,
        'Q' => CanvasSvgPathCommand.QuadraticAbsolute,
        'q' => CanvasSvgPathCommand.QuadraticRelative,
        'T' => CanvasSvgPathCommand.QuadraticSmoothAbsolute,
        't' => CanvasSvgPathCommand.QuadraticSmoothRelative,
        'A' => CanvasSvgPathCommand.ArcAbsolute,
        'a' => CanvasSvgPathCommand.ArcRelative,
        _ => CanvasSvgPathCommand.ClosePath
    };

    private static bool TryReadFloat(string s, ref int i, out float val)
    {
        val = 0f;
        while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
        if (i >= s.Length) return false;
        int start = i;
        if (s[i] == '-' || s[i] == '+') i++;
        bool dot = false;
        while (i < s.Length && (char.IsDigit(s[i]) || (s[i] == '.' && !dot)))
        {
            if (s[i] == '.') dot = true;
            i++;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            i++;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
            while (i < s.Length && char.IsDigit(s[i])) i++;
        }
        if (i == start) return false;
        return float.TryParse(s[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }
}
