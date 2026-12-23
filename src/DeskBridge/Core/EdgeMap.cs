namespace DeskBridge.Core;

public enum Side : byte { Left, Right, Top, Bottom }

/// <summary>Geometry for crossing a screen edge. Heights are carried as a 0..1 ratio so the two screens can differ in size.</summary>
public static class EdgeMap
{
    const int Inset = 2; // land just inside the edge, so jitter does not cross straight back

    public static Side Opposite(Side side) => side switch
    {
        Side.Left => Side.Right,
        Side.Right => Side.Left,
        Side.Top => Side.Bottom,
        _ => Side.Top,
    };

    static bool IsHorizontal(Side side) => side is Side.Left or Side.Right;

    /// <summary>True when the point has been pushed past the given edge, within the edge's own length.</summary>
    public static bool IsBeyond(Rectangle r, Side side, Point p)
    {
        bool alongside = IsHorizontal(side) ? p.Y >= r.Top && p.Y < r.Bottom : p.X >= r.Left && p.X < r.Right;
        return alongside && side switch
        {
            Side.Left => p.X < r.Left,
            Side.Right => p.X >= r.Right,
            Side.Top => p.Y < r.Top,
            _ => p.Y >= r.Bottom,
        };
    }

    public static float Ratio(Rectangle r, Side side, Point p)
    {
        float value = IsHorizontal(side) ? (p.Y - r.Top) / (float)(r.Height - 1) : (p.X - r.Left) / (float)(r.Width - 1);
        return Math.Clamp(value, 0f, 1f);
    }

    public static Point PointAt(Rectangle r, Side side, float ratio)
    {
        ratio = float.IsFinite(ratio) ? Math.Clamp(ratio, 0f, 1f) : 0.5f;
        int x = r.Left + (int)MathF.Round(ratio * (r.Width - 1));
        int y = r.Top + (int)MathF.Round(ratio * (r.Height - 1));
        return side switch
        {
            Side.Left => new(r.Left + Inset, y),
            Side.Right => new(r.Right - 1 - Inset, y),
            Side.Top => new(x, r.Top + Inset),
            _ => new(x, r.Bottom - 1 - Inset),
        };
    }

    public static Point Clamp(Rectangle r, Point p) =>
        new(Math.Clamp(p.X, r.Left, r.Right - 1), Math.Clamp(p.Y, r.Top, r.Bottom - 1));

    /// <summary>Sides of a screen that do not lead to another screen.</summary>
    public static IEnumerable<Side> FreeSides(Rectangle[] screens, Rectangle r)
    {
        foreach (var side in Enum.GetValues<Side>())
        {
            var mid = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            var outside = side switch
            {
                Side.Left => mid with { X = r.Left - 1 },
                Side.Right => mid with { X = r.Right },
                Side.Top => mid with { Y = r.Top - 1 },
                _ => mid with { Y = r.Bottom },
            };
            if (!screens.Any(s => s.Contains(outside))) yield return side;
        }
    }
}
