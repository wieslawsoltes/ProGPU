namespace Windows.Foundation;

public delegate void TypedEventHandler<TSender, TResult>(
    TSender sender,
    TResult args);

public interface IAsyncAction
{
    Task AsTask();

    System.Runtime.CompilerServices.TaskAwaiter GetAwaiter();
}

public interface IAsyncOperation<TResult>
{
    Task<TResult> AsTask();

    System.Runtime.CompilerServices.TaskAwaiter<TResult>
        GetAwaiter();
}

public readonly record struct Point(
    double X,
    double Y)
{
    public static implicit operator System.Numerics.Vector2(
        Point value) =>
        new((float)value.X, (float)value.Y);

    public static implicit operator Point(
        System.Numerics.Vector2 value) =>
        new(value.X, value.Y);
}

public readonly record struct Size(
    double Width,
    double Height)
{
    public static Size Empty => new(double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => Width < 0d || Height < 0d;
}

public readonly record struct Rect(
    double X,
    double Y,
    double Width,
    double Height)
{
    public static Rect Empty => new(
        double.PositiveInfinity,
        double.PositiveInfinity,
        double.NegativeInfinity,
        double.NegativeInfinity);

    public Rect(Point point1, Point point2)
        : this(
            Math.Min(point1.X, point2.X),
            Math.Min(point1.Y, point2.Y),
            Math.Max(Math.Max(point1.X, point2.X) - Math.Min(point1.X, point2.X), 0d),
            Math.Max(Math.Max(point1.Y, point2.Y) - Math.Min(point1.Y, point2.Y), 0d))
    {
    }

    public Rect(Point location, Size size)
        : this(
            size.IsEmpty ? double.PositiveInfinity : location.X,
            size.IsEmpty ? double.PositiveInfinity : location.Y,
            size.IsEmpty ? double.NegativeInfinity : size.Width,
            size.IsEmpty ? double.NegativeInfinity : size.Height)
    {
    }

    public bool IsEmpty => Width < 0d || Height < 0d;

    public double Left => X;

    public double Top => Y;

    public double Right => IsEmpty ? double.NegativeInfinity : X + Width;

    public double Bottom => IsEmpty ? double.NegativeInfinity : Y + Height;

    public bool Contains(Point point) =>
        !IsEmpty &&
        point.X >= X &&
        point.X <= X + Width &&
        point.Y >= Y &&
        point.Y <= Y + Height;

    public static Rect Intersect(Rect a, Rect b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            return Empty;
        }

        double left = Math.Max(a.X, b.X);
        double top = Math.Max(a.Y, b.Y);
        double right = Math.Min(a.X + a.Width, b.X + b.Width);
        double bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
        if (right < left || bottom < top)
        {
            return Empty;
        }

        return new Rect(left, top, right - left, bottom - top);
    }

    public Rect Intersect(Rect rect) => Intersect(this, rect);

    public static Rect Union(Rect a, Rect b)
    {
        if (a.IsEmpty)
        {
            return b;
        }
        if (b.IsEmpty)
        {
            return a;
        }

        double left = Math.Min(a.X, b.X);
        double top = Math.Min(a.Y, b.Y);
        double right = Math.Max(a.X + a.Width, b.X + b.Width);
        double bottom = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new Rect(left, top, Math.Max(right - left, 0d), Math.Max(bottom - top, 0d));
    }

    public Rect Union(Rect rect) => Union(this, rect);

    public Rect Union(Point point) => Union(this, new Rect(point.X, point.Y, 0d, 0d));
}
