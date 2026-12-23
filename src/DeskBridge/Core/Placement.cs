namespace DeskBridge.Core;

/// <summary>Where the laptop sits beside the PC's monitors, like the Windows display settings.</summary>
public static class Placement
{
    static bool IsHorizontal(Side side) => side is Side.Left or Side.Right;

    /// <summary>Centered against one side of a screen.</summary>
    public static Point Beside(Rectangle s, Side side, Size laptop) => side switch
    {
        Side.Left => new(s.Left - laptop.Width, s.Top + (s.Height - laptop.Height) / 2),
        Side.Right => new(s.Right, s.Top + (s.Height - laptop.Height) / 2),
        Side.Top => new(s.Left + (s.Width - laptop.Width) / 2, s.Top - laptop.Height),
        _ => new(s.Left + (s.Width - laptop.Width) / 2, s.Bottom),
    };

    /// <summary>
    /// The closest place that touches a screen without covering any.
    /// Within the magnet distance, it also lines up with a screen's edges or center.
    /// </summary>
    public static Rectangle Snap(Rectangle[] screens, Rectangle laptop, int magnet)
    {
        var best = laptop;
        long bestDistance = long.MaxValue;
        foreach (var s in screens)
        {
            foreach (var side in Enum.GetValues<Side>())
            {
                bool horizontal = IsHorizontal(side);
                int wanted = horizontal ? laptop.Y : laptop.X, length = horizontal ? laptop.Height : laptop.Width;
                (int Start, int End) Span(Rectangle r) => horizontal ? (r.Top, r.Bottom) : (r.Left, r.Right);
                Rectangle At(int along)
                {
                    var p = Beside(s, side, laptop.Size);
                    return new Rectangle(horizontal ? p with { Y = along } : p with { X = along }, laptop.Size);
                }
                bool Fits(int along) => !screens.Any(o => o.IntersectsWith(At(along)));

                var (start, end) = Span(s);
                int overlap = Math.Min(length, end - start) / 8; // enough shared edge to hit with the mouse
                int low = start - length + overlap, high = end - overlap;
                int plain = Math.Clamp(wanted, low, high);

                var options = new List<int>();
                var aligned = screens.Select(Span)
                    .SelectMany(o => new[] { o.Start, o.End - length, (o.Start + o.End - length) / 2 })
                    .Where(a => Math.Abs(a - wanted) <= magnet && a >= low && a <= high && Fits(a))
                    .OrderBy(a => Math.Abs(a - wanted)).ToArray();
                if (aligned.Length > 0) options.Add(aligned[0]);
                else if (Fits(plain)) options.Add(plain);
                else options.AddRange(screens.Select(Span).SelectMany(o => new[] { o.Start - length, o.End }).Where(a => a >= low && a <= high && Fits(a)));

                foreach (int along in options)
                {
                    var r = At(along);
                    long dx = r.X - laptop.X, dy = r.Y - laptop.Y, distance = dx * dx + dy * dy;
                    if (distance < bestDistance) (best, bestDistance) = (r, distance);
                }
            }
        }
        return best;
    }

    /// <summary>Every stretch of screen edge that leads to the laptop, with the side of the screen it is on.</summary>
    public static IEnumerable<(Rectangle Screen, Side Side, int From, int To)> Touching(Rectangle[] screens, Rectangle laptop)
    {
        foreach (var s in screens)
        {
            int top = Math.Max(s.Top, laptop.Top), bottom = Math.Min(s.Bottom, laptop.Bottom);
            int left = Math.Max(s.Left, laptop.Left), right = Math.Min(s.Right, laptop.Right);
            if (top < bottom && laptop.Right == s.Left) yield return (s, Side.Left, top, bottom);
            if (top < bottom && laptop.Left == s.Right) yield return (s, Side.Right, top, bottom);
            if (left < right && laptop.Bottom == s.Top) yield return (s, Side.Top, left, right);
            if (left < right && laptop.Top == s.Bottom) yield return (s, Side.Bottom, left, right);
        }
    }

    /// <summary>The laptop's side that a cursor pushed to this point goes in through, or null if it did not pass a shared edge.</summary>
    public static Side? EntrySide(Rectangle[] screens, Rectangle laptop, Point p)
    {
        foreach (var t in Touching(screens, laptop))
            if (EdgeMap.IsBeyond(t.Screen, t.Side, p)) return EdgeMap.Opposite(t.Side);
        return null;
    }

    /// <summary>Where the cursor reappears on the PC after leaving the laptop through the given side of it.</summary>
    public static Point ReturnPoint(Rectangle[] screens, Rectangle laptop, Side laptopSide, float ratio)
    {
        var exit = EdgeMap.PointAt(laptop, laptopSide, ratio);
        var side = EdgeMap.Opposite(laptopSide);
        int along = IsHorizontal(side) ? exit.Y : exit.X;
        var options = Touching(screens, laptop).Where(t => t.Side == side)
            .OrderBy(t => Math.Abs(Math.Clamp(along, t.From, t.To - 1) - along)).ToArray();
        if (options.Length == 0) return new(screens[0].Left + screens[0].Width / 2, screens[0].Top + screens[0].Height / 2);
        var best = options[0];
        int landing = Math.Clamp(along, best.From, best.To - 1);
        var inside = EdgeMap.PointAt(best.Screen, side, 0.5f);
        return IsHorizontal(side) ? inside with { Y = landing } : inside with { X = landing };
    }
}
