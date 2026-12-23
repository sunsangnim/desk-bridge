using System.Drawing;
using DeskBridge.App;
using DeskBridge.Core;

namespace DeskBridge.Tests;

public class PlacementTests
{
    static readonly Rectangle Upper = new(0, -1080, 1920, 1080), Lower = new(0, 0, 1920, 1080);
    static readonly Rectangle[] Screens = [Lower, Upper];

    static Rectangle Laptop(int x, int y) => new(x, y, 1920, 1080);

    [Theory]
    [InlineData(-2500, -700, -1920, -700)]  // left, keeps its height
    [InlineData(2300, -300, 1920, -300)]    // right, straddling both monitors
    [InlineData(200, -2600, 200, -2160)]    // above
    [InlineData(-300, 1500, -300, 1080)]    // below
    [InlineData(-1500, -900, -1920, -900)]  // dropped partly on a monitor: pushed out
    [InlineData(-1950, -1060, -1920, -1080)] // close to aligned: snaps level
    public void Snaps_to_the_nearest_free_edge(int x, int y, int toX, int toY) =>
        Assert.Equal(Laptop(toX, toY), Placement.Snap(Screens, Laptop(x, y), 50));

    [Fact]
    public void Always_ends_up_touching_and_never_overlapping()
    {
        Rectangle[] uneven = [new(0, 0, 2560, 1440), new(2560, 300, 1080, 1920), new(-1280, 700, 1280, 720)];
        foreach (var screens in new[] { Screens, uneven })
            for (int x = -5000; x <= 5000; x += 370)
                for (int y = -5000; y <= 5000; y += 370)
                {
                    var p = Placement.Snap(screens, Laptop(x, y), 50);
                    Assert.DoesNotContain(screens, s => s.IntersectsWith(p));
                    Assert.NotEmpty(Placement.Touching(screens, p));
                    Assert.Equal(p, Placement.Snap(screens, p, 0));
                }
    }

    sealed class Platform : IHostPlatform
    {
        public Point Restored;
        public Point PinPoint => new(960, 540);
        public void PinCursor() { }
        public void RestoreCursor(Point p) => Restored = p;
        public bool IsFullscreenAppVisible(bool exceptBrowsers) => false;
        public void LockWorkstation() { }
    }

    [Fact]
    public void Offset_laptop_crosses_only_where_it_touches()
    {
        List<Message> sent = [];
        var platform = new Platform();
        var c = new SwitchController(platform, sent.Add);
        c.SetLayout(Screens, Laptop(1920, -540)); // right side, half beside each monitor
        c.SetConnected(true);
        Assert.False(c.OnMove(new(1925, -800)));
        Assert.False(c.OnMove(new(1925, 800)));

        Assert.True(c.OnMove(new(1925, -270)));
        var e = Assert.IsType<Enter>(Assert.Single(sent));
        Assert.Equal(Side.Left, e.Side);
        Assert.Equal(0.25f, e.Ratio, 0.01);

        c.OnPeerLeave(e.Session, 0.75f); // comes back beside the lower monitor
        Assert.InRange(platform.Restored.X, 1915, 1919);
        Assert.InRange(platform.Restored.Y, 265, 275);
    }

    [Fact]
    public void Returning_beside_no_monitor_lands_on_the_nearest_spot()
    {
        List<Message> sent = [];
        var platform = new Platform();
        var c = new SwitchController(platform, sent.Add);
        c.SetLayout(Screens, Laptop(-1920, -1620)); // sticks out above the upper monitor
        c.SetConnected(true);
        Assert.True(c.OnMove(new(-3, -1000)));
        c.OnPeerLeave(((Enter)sent[0]).Session, 0.1f);
        Assert.InRange(platform.Restored.X, 0, 5);
        Assert.Equal(-1080, platform.Restored.Y);
    }

    [Fact]
    public void Arrow_keys_slide_along_an_edge_and_jump_across()
    {
        using var picker = new LayoutPicker(Theme.Light) { Size = new Size(420, 320) };
        picker.SetLayout(Screens, 0, Laptop(1920, -1080));
        Rectangle moved = default;
        picker.Moved += r => moved = r;
        picker.Nudge(new Size(0, 40));
        Assert.Equal(Laptop(1920, -1040), moved);
        picker.Nudge(new Size(-40, 0));
        Assert.True(moved.X < 1920);
        for (int i = 0; i < 200 && moved.X > -1920; i++) picker.Nudge(new Size(-40, 0));
        Assert.Equal(-1920, moved.X);
    }

    [Fact]
    public void Dragging_in_the_picker_reports_the_snapped_place()
    {
        using var picker = new LayoutPicker(Theme.Light) { Size = new Size(420, 320) };
        picker.SetLayout(Screens, 0, Laptop(1920, -1080));
        Rectangle? moved = null;
        picker.Moved += r => moved = r;

        var from = Point.Round(picker.ToView(new Point(1920 + 960, -540)));
        var to = Point.Round(picker.ToView(new Point(-1920 + 960, 300)));
        picker.BeginDrag(to); // not on the laptop
        picker.EndDrag();
        Assert.Null(moved);
        picker.BeginDrag(from);
        picker.DragTo(to);
        picker.EndDrag();
        Assert.Equal(-1920, moved!.Value.X);
        Assert.InRange(moved.Value.Y, -270, -210);
    }
}
