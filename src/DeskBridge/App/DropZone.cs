using DeskBridge.Win;

namespace DeskBridge.App;

/// <summary>
/// A panel at the screen edge that takes files dragged towards the other device.
/// Windows does not tell which drags carry files until they are over a window of ours, so it opens
/// practically invisible and only shows itself when files arrive.
/// </summary>
public class DropZone : Form
{
    const double Hidden = 0.01;
    readonly string _peer;
    readonly Action<string[]> _dropped;
    readonly System.Windows.Forms.Timer _close = new() { Interval = 500 }; // the drop itself comes just after the button is let go
    Theme _theme = Theme.Current;

    /// <param name="peer">The other device with its particle, such as "노트북으로".</param>
    public DropZone(string peer, Action<string[]> dropped)
    {
        (_peer, _dropped) = (peer, dropped);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Malgun Gothic", 11);
        Opacity = Hidden;
        AllowDrop = true;
        DoubleBuffered = true;
        _close.Tick += (_, _) => CloseZone();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80 | 0x8; // no activate, tool window, topmost
            return p;
        }
    }

    /// <summary>Open under the cursor, against the edge it is being pushed to.</summary>
    public void Offer(Point at)
    {
        _close.Stop();
        _theme = Theme.Current;
        Opacity = Hidden;
        var screen = Screen.FromPoint(at).Bounds;
        Location = screen.Location; // first, so the size uses that monitor's scale
        Bounds = Place(screen, at, new Size(LogicalToDeviceUnits(240), LogicalToDeviceUnits(140)));
        Show();
    }

    public static Rectangle Place(Rectangle screen, Point at, Size size) => new(
        Math.Clamp(at.X - size.Width / 2, screen.Left, screen.Right - size.Width),
        Math.Clamp(at.Y - size.Height / 2, screen.Top, screen.Bottom - size.Height), size.Width, size.Height);

    /// <summary>The button was let go.</summary>
    public void Finish()
    {
        if (Visible) _close.Start();
    }

    void CloseZone()
    {
        _close.Stop();
        Hide();
        Opacity = Hidden;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        bool takes = e.Data is { } data && ClipboardSync.ReadFiles(data) is not null && e.AllowedEffect.HasFlag(DragDropEffects.Copy);
        e.Effect = takes ? DragDropEffects.Copy : DragDropEffects.None;
        if (takes) Opacity = 0.96;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        var files = e.Data is { } data ? ClipboardSync.ReadFiles(data) : null;
        CloseZone();
        if (files is not null) _dropped(files);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Card);
        using var pen = new Pen(_theme.Accent, LogicalToDeviceUnits(2)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        int gap = LogicalToDeviceUnits(8);
        e.Graphics.DrawRectangle(pen, gap, gap, Width - gap * 2, Height - gap * 2);
        TextRenderer.DrawText(e.Graphics, $"여기에 놓으면\n{_peer} 보내요", Font, ClientRectangle, _theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _close.Dispose();
        base.Dispose(disposing);
    }
}
