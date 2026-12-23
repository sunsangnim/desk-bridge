using System.Drawing.Drawing2D;
using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>A small map of the PC's monitors with a laptop to drag around them.</summary>
public sealed class LayoutPicker : Control
{
    readonly Theme _theme;
    Rectangle[] _screens = [];
    Rectangle _laptop, _dragged;
    int _primary;
    Point? _grab; // where the drag started, in view coordinates

    /// <summary>The laptop was dropped. Carries its snapped place.</summary>
    public event Action<Rectangle>? Moved;

    public LayoutPicker(Theme theme)
    {
        _theme = theme;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleDescription = "화살표 키로 옮길 수 있어요";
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
        Focus();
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

    protected override bool IsInputKey(Keys key) => key is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(key);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyCode switch
        {
            Keys.Left => new Size(-40, 0),
            Keys.Right => new Size(40, 0),
            Keys.Up => new Size(0, -40),
            Keys.Down => new Size(0, 40),
            _ => Size.Empty,
        };
        if (step != Size.Empty) Nudge(step);
    }

    /// <summary>Slides along the edge, or jumps to the next free edge when the way is blocked.</summary>
    public void Nudge(Size step)
    {
        if (_screens.Length == 0 || _grab is not null) return;
        var wanted = _laptop;
        for (int i = 0; i < 300; i++)
        {
            wanted.Offset(step.Width, step.Height);
            var to = Placement.Snap(_screens, wanted, 0);
            if ((to.X - _laptop.X) * step.Width + (to.Y - _laptop.Y) * step.Height <= 0) continue;
            _laptop = to;
            Invalidate();
            Moved?.Invoke(to);
            return;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Card);
        bool focus = Focused && ShowFocusCues;
        Draw.Fill(g, new RectangleF(1, 1, Width - 2.5f, Height - 2.5f), LogicalToDeviceUnits(9), _theme.Inset, focus ? _theme.Text : _theme.Border, focus ? 2 : 1);
        int pitch = LogicalToDeviceUnits(16);
        using var dot = new SolidBrush(Theme.Mix(_theme.Inset, _theme.Muted, .24f));
        if (!SystemInformation.HighContrast)
            for (int y = pitch; y < Height - pitch / 2; y += pitch)
                for (int x = pitch; x < Width - pitch / 2; x += pitch)
                    g.FillEllipse(dot, x, y, pitch / 10f, pitch / 10f);
        if (_screens.Length == 0) return;

        for (int i = 0; i < _screens.Length; i++)
            Box(g, _screens[i], _theme.Screen, _theme.OnScreen, i == _primary ? "주 모니터" : "모니터", $"{_screens[i].Width} × {_screens[i].Height}");

        var place = _grab is null ? _laptop : Snapped();
        if (_grab is null)
        {
            Box(g, _laptop, _theme.Accent, _theme.OnAccent, "노트북");
        }
        else
        {
            using var path = Draw.Round(RectangleF.Inflate(ToView(place), -2, -2), LogicalToDeviceUnits(4));
            using var dashed = new Pen(_theme.Accent, 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawPath(dashed, path);
            Box(g, _dragged, Color.FromArgb(190, _theme.Accent), _theme.OnAccent, "노트북");
        }

        using var edge = new Pen(SystemInformation.HighContrast ? _theme.Text : Color.FromArgb(45, 199, 178), LogicalToDeviceUnits(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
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

    void Box(Graphics g, Rectangle world, Color fill, Color ink, string text, string? detail = null)
    {
        var r = RectangleF.Inflate(ToView(world), -3, -3);
        if (r.Width <= 0 || r.Height <= 0) return;
        Draw.Fill(g, r, LogicalToDeviceUnits(7), fill);
        using var small = new Font(Font.FontFamily, 8);
        int line = Font.Height;
        var middle = Rectangle.Round(r);
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        if (detail is null && r.Height >= line * 2.4f)
        {
            int icon = LogicalToDeviceUnits(21);
            Draw.Device(g, new(middle.X + (middle.Width - icon) / 2f, middle.Y + middle.Height / 2f - icon, icon, icon), ink, true);
            middle.Y += icon / 2;
        }
        if (detail is null || r.Height < line * 2.2f)
        {
            TextRenderer.DrawText(g, text, Font, middle, ink, flags);
            return;
        }
        TextRenderer.DrawText(g, text, Font, middle with { Y = middle.Y - line / 2 }, ink, flags);
        TextRenderer.DrawText(g, detail, small, middle with { Y = middle.Y + line / 2 }, Theme.Mix(_theme.Screen, ink, 0.75f), flags);
    }
}
