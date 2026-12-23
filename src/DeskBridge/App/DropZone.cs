using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DeskBridge.Core;
using DeskBridge.Win;

namespace DeskBridge.App;

public class DropZone : Form
{
    readonly Action<string[]> _dropped;
    readonly System.Windows.Forms.Timer _close = new() { Interval = 500 }; // the drop arrives just after release
    Theme _theme = Theme.Current;
    Side _side;
    Point _at;
    public bool Highlighted { get; private set; }

    public DropZone(string peer, Action<string[]> dropped)
    {
        AccessibleName = $"{peer} 보내기";
        _dropped = dropped;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        AllowDrop = true;
        _close.Tick += (_, _) => CloseZone();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x80000; // no activate, tool window, topmost, layered
            return p;
        }
    }

    public void Offer(Point at, Side side)
    {
        _close.Stop();
        _side = side;
        _theme = Theme.Current;
        Highlighted = false;
        var screen = Screen.FromPoint(at).Bounds;
        _ = Handle;
        Location = screen.Location; // adopt the target DPI before measuring
        Bounds = Place(screen, side, LogicalToDeviceUnits(88));
        if (Render()) Show();
        else Hide();
    }

    public static Rectangle Place(Rectangle screen, Side side, int depth) => side switch
    {
        Side.Left => screen with { Width = depth },
        Side.Right => screen with { X = screen.Right - depth, Width = depth },
        Side.Top => screen with { Height = depth },
        _ => screen with { Y = screen.Bottom - depth, Height = depth },
    };

    public void Finish()
    {
        if (Visible) _close.Start();
    }

    void CloseZone()
    {
        _close.Stop();
        Hide();
        Highlighted = false;
    }

    static string[]? Files(DragEventArgs e) =>
        e.AllowedEffect.HasFlag(DragDropEffects.Copy) && e.Data is { } data ? ClipboardSync.ReadFiles(data) : null;

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        Highlighted = Files(e) is not null;
        e.Effect = Highlighted ? DragDropEffects.Copy : DragDropEffects.None;
        _at = new(e.X - Left, e.Y - Top);
        if (Visible) Render();
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effect = Highlighted && e.AllowedEffect.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        Highlighted = false;
        if (Visible) Render();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        var files = Files(e);
        e.Effect = files is null ? DragDropEffects.None : DragDropEffects.Copy;
        CloseZone();
        if (files is not null) _dropped(files);
    }

    public static Bitmap Surface(Size size, Side side, Theme theme, Point? cursor)
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(1, theme.Accent)); // fully transparent pixels cannot receive DragEnter
        if (cursor is not { } p) return bitmap;

        bool vertical = side is Side.Left or Side.Right;
        int depth = vertical ? size.Width : size.Height, length = vertical ? size.Height : size.Width;
        float along = Math.Clamp(vertical ? p.Y : p.X, depth / 4, length - depth / 4);
        PointF Map(float x, float y) => side switch
        {
            Side.Left => new(x, y),
            Side.Right => new(size.Width - x, y),
            Side.Top => new(y, x),
            _ => new(y, size.Height - x),
        };

        using var glow = new LinearGradientBrush(Map(0, 0), Map(depth, 0), Color.FromArgb(150, theme.Accent), Color.FromArgb(0, theme.Accent));
        glow.Blend = new Blend { Positions = [0, .12f, .36f, .7f, 1], Factors = [0, .38f, .75f, .96f, 1] };
        g.FillRectangle(glow, 0, 0, size.Width, size.Height);
        using var rim = new Pen(theme.Accent, depth / 22f);
        g.DrawLine(rim, Map(0, 0), Map(0, length));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float u = depth / 88f;
        using var pen = new Pen(theme.OnAccent, 2 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        var center = Map(28 * u, along);
        Draw.Fill(g, new(center.X - 14 * u, center.Y - 14 * u, 28 * u, 28 * u), 14 * u, theme.Accent);
        g.DrawLines(pen, new PointF[] { Map(30 * u, along - 5 * u), Map(25 * u, along), Map(30 * u, along + 5 * u) });
        return bitmap;
    }

    bool Render()
    {
        using var bitmap = Surface(Size, _side, _theme, Highlighted ? _at : null);
        var handle = bitmap.GetHbitmap(Color.FromArgb(0));
        var dc = Native.CreateCompatibleDC(0);
        var old = Native.SelectObject(dc, handle);
        try
        {
            var at = Location;
            var size = Size;
            var origin = Point.Empty;
            var blend = new Native.BLENDFUNCTION { Alpha = 255, Format = 1 };
            return Native.UpdateLayeredWindow(Handle, 0, ref at, ref size, dc, ref origin, 0, ref blend, 2);
        }
        finally
        {
            Native.SelectObject(dc, old);
            Native.DeleteObject(handle);
            Native.DeleteDC(dc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _close.Dispose();
        base.Dispose(disposing);
    }
}
