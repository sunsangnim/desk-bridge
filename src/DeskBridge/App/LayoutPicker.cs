using System.Drawing.Drawing2D;
using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>A small map of the PC's monitors with a laptop to drag around them.</summary>
public sealed class LayoutPicker : Control
{
    static readonly Color Accent = Color.FromArgb(0, 150, 90);

    Rectangle[] _screens = [];
    Rectangle _laptop, _dragged;
    int _primary;
    Point? _grab; // where the drag started, in view coordinates

    /// <summary>The laptop was dropped. Carries its snapped place.</summary>
    public event Action<Rectangle>? Moved;

    public LayoutPicker()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "노트북 위치";
    }

    public void SetLayout(Rectangle[] screens, int primary, Rectangle laptop)
    {
        (_screens, _primary, _laptop, _grab) = (screens, primary, laptop, null);
        Invalidate();
    }

    // Leaves room for the laptop on every side, so the map does not rescale during a drag.
    (float Scale, PointF Origin) View()
    {
        var world = _screens.Aggregate(Rectangle.Union);
        world.Inflate(_laptop.Width * 11 / 10, _laptop.Height * 11 / 10);
        float scale = Math.Min((float)ClientSize.Width / world.Width, (float)ClientSize.Height / world.Height);
        return (scale, new(ClientSize.Width / 2f - (world.X + world.Width / 2f) * scale, ClientSize.Height / 2f - (world.Y + world.Height / 2f) * scale));
    }

    public PointF ToView(Point p)
    {
        var (scale, origin) = View();
        return new(origin.X + p.X * scale, origin.Y + p.Y * scale);
    }

    RectangleF ToView(Rectangle r)
    {
        var at = ToView(r.Location);
        float scale = View().Scale;
        return new(at.X, at.Y, r.Width * scale, r.Height * scale);
    }

    Rectangle Snapped() => Placement.Snap(_screens, _dragged, (int)(7 / View().Scale));

    public void BeginDrag(Point at)
    {
        if (_screens.Length == 0 || !ToView(_laptop).Contains(at)) return;
        (_grab, _dragged) = (at, _laptop);
    }

    public void DragTo(Point at)
    {
        if (_grab is not { } grab) return;
        float scale = View().Scale;
        _dragged = _laptop;
        _dragged.Offset((int)((at.X - grab.X) / scale), (int)((at.Y - grab.Y) / scale));
        Invalidate();
    }

    public void EndDrag()
    {
        if (_grab is null) return;
        _grab = null;
        var to = Snapped();
        Invalidate();
        if (to == _laptop) return;
        _laptop = to;
        Moved?.Invoke(to);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) BeginDrag(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        DragTo(e.Location);
        Cursor = _grab is not null || (_screens.Length > 0 && ToView(_laptop).Contains(e.Location)) ? Cursors.SizeAll : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) EndDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture || _grab is null) return;
        _grab = null; // interrupted, for example by Alt+Tab: put it back
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var border = new Pen(Color.LightGray)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (_screens.Length == 0) return;

        for (int i = 0; i < _screens.Length; i++) Box(g, _screens[i], Color.FromArgb(60, 66, 74), i == _primary ? "주 모니터" : "모니터");

        var place = _grab is null ? _laptop : Snapped();
        if (_grab is null)
        {
            Box(g, _laptop, Accent, "노트북");
        }
        else
        {
            var target = RectangleF.Inflate(ToView(place), -1, -1);
            using var dashed = new Pen(Accent, 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(dashed, target.X, target.Y, target.Width, target.Height);
            Box(g, _dragged, Color.FromArgb(170, Accent), "노트북");
        }

        using var edge = new Pen(Color.FromArgb(0, 220, 130), 4);
        foreach (var t in Placement.Touching(_screens, place))
        {
            var (from, to) = t.Side switch
            {
                Side.Left => (new Point(t.Screen.Left, t.From), new Point(t.Screen.Left, t.To)),
                Side.Right => (new Point(t.Screen.Right, t.From), new Point(t.Screen.Right, t.To)),
                Side.Top => (new Point(t.From, t.Screen.Top), new Point(t.To, t.Screen.Top)),
                _ => (new Point(t.From, t.Screen.Bottom), new Point(t.To, t.Screen.Bottom)),
            };
            g.DrawLine(edge, ToView(from), ToView(to));
        }
    }

    void Box(Graphics g, Rectangle world, Color color, string text)
    {
        var r = RectangleF.Inflate(ToView(world), -1, -1);
        using var fill = new SolidBrush(color);
        g.FillRectangle(fill, r);
        TextRenderer.DrawText(g, text, Font, Rectangle.Round(r), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
