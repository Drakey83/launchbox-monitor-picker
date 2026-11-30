namespace LaunchBoxMonitorPicker.Core.Geometry;

/// <summary>A rectangle in virtual-screen pixel coordinates.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public (int X, int Y) Center => (X + (Width / 2), Y + (Height / 2));

    public long Area => IsEmpty ? 0 : (long)Width * Height;

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, right - left, bottom - top);

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public PixelRect Intersect(PixelRect other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top ? default : FromEdges(left, top, right, bottom);
    }

    /// <summary>Returns a rectangle of this size centred inside <paramref name="container"/>, shrunk to fit if needed.</summary>
    public PixelRect CenteredIn(PixelRect container)
    {
        var width = Math.Min(Width, container.Width);
        var height = Math.Min(Height, container.Height);
        return new PixelRect(
            container.X + ((container.Width - width) / 2),
            container.Y + ((container.Height - height) / 2),
            width,
            height);
    }

    /// <summary>True when the two rectangles are equal within <paramref name="tolerance"/> pixels on every edge.</summary>
    public bool ApproximatelyEquals(PixelRect other, int tolerance = 2) =>
        Math.Abs(X - other.X) <= tolerance &&
        Math.Abs(Y - other.Y) <= tolerance &&
        Math.Abs(Right - other.Right) <= tolerance &&
        Math.Abs(Bottom - other.Bottom) <= tolerance;

    public override string ToString() => $"{Width}x{Height} at ({X},{Y})";
}
