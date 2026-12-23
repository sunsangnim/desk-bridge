using System.Drawing;
using System.Text;
using System.Windows.Forms;
using DeskBridge.App;
using DeskBridge.Core;
using DeskBridge.Win;

namespace DeskBridge.Tests;

public class WindowsTests
{
    [Theory]
    [InlineData(0, 1920)]
    [InlineData(-1080, 2160)]
    [InlineData(0, 2560)]
    [InlineData(-1920, 5760)]
    public void Absolute_coordinates_map_back_to_the_same_pixel(int origin, int size)
    {
        for (int pos = origin; pos < origin + size; pos++)
            Assert.Equal(pos, origin + (int)((long)Injector.ToAbsolute(pos, origin, size) * size / 65536));
    }

    [Theory]
    [InlineData(0x41, 0x1E, false, 0, 0x1E, 0x8)]     // A by scan code
    [InlineData(0x25, 0x4B, true, 0, 0x4B, 0x9)]      // left arrow, extended
    [InlineData(0x15, 0x38, true, 0x15, 0x38, 0x1)]   // Hangul key by virtual key
    [InlineData(0x19, 0x1D, true, 0x19, 0x1D, 0x1)]   // Hanja key by virtual key
    [InlineData(0xAF, 0, true, 0xAF, 0, 0x1)]         // volume key without a scan code
    [InlineData(0xE7, 0xAC00, false, 0, 0xAC00, 0x4)] // Unicode packet
    public void Keys_use_the_right_injection_mode(int vk, int scan, bool ext, int outVk, int outScan, uint flags)
    {
        var result = Injector.KeyFlags(new KeyInput((ushort)vk, (ushort)scan, ext, true));
        Assert.Equal(((ushort)outVk, (ushort)outScan, flags), result);
    }

    static DataObject With(params (string Format, object Value)[] items)
    {
        var d = new DataObject();
        foreach (var (format, value) in items) d.SetData(format, value);
        return d;
    }

    [Fact]
    public void Clipboard_filter()
    {
        Assert.True(ClipboardSync.ShouldSend(With((DataFormats.UnicodeText, "안녕"))));
        Assert.False(ClipboardSync.ShouldSend(ClipboardSync.CreateDataObject(ClipKind.Text, Encoding.UTF8.GetBytes("받은 글"))));
        Assert.False(ClipboardSync.ShouldSend(With((DataFormats.UnicodeText, "x"), ("ExcludeClipboardContentFromMonitorProcessing", "1"))));
        Assert.False(ClipboardSync.ShouldSend(With((DataFormats.UnicodeText, "x"), ("CanIncludeInClipboardHistory", new MemoryStream(new byte[4])))));
        Assert.False(ClipboardSync.ShouldSend(With((DataFormats.UnicodeText, "x"), ("CanUploadToCloudClipboard", new MemoryStream(new byte[4])))));
        Assert.True(ClipboardSync.ShouldSend(With((DataFormats.UnicodeText, "x"), ("CanIncludeInClipboardHistory", new MemoryStream([1, 0, 0, 0])))));
        Assert.Equal("C:\\a.txt", Assert.Single(ClipboardSync.ReadFiles(With((DataFormats.FileDrop, new[] { "C:\\a.txt" }), (DataFormats.UnicodeText, "x")))!));
        var received = ClipboardSync.CreateFilesObject(["C:\\a.txt"]);
        Assert.False(ClipboardSync.ShouldSend(received));
        Assert.Equal("C:\\a.txt", Assert.Single(ClipboardSync.ReadFiles(received)!));
    }

    [Fact]
    public void Clipboard_content_survives_the_trip()
    {
        var (kind, data) = ClipboardSync.Read(With((DataFormats.UnicodeText, "한글\r\n😀")))!.Value;
        Assert.Equal("한글\r\n😀", ClipboardSync.CreateDataObject(kind, data).GetData(DataFormats.UnicodeText));

        using var bitmap = new Bitmap(4, 3);
        bitmap.SetPixel(1, 1, Color.Red);
        (kind, data) = ClipboardSync.Read(With((DataFormats.Bitmap, bitmap)))!.Value;
        Assert.Equal(ClipKind.Image, kind);
        var back = Assert.IsType<Bitmap>(ClipboardSync.CreateDataObject(kind, data).GetData(DataFormats.Bitmap));
        Assert.Equal(new Size(4, 3), back.Size);
        Assert.Equal(Color.Red.ToArgb(), back.GetPixel(1, 1).ToArgb());
        Assert.Null(ClipboardSync.Read(new DataObject()));
    }

    [Fact]
    public void Settings_round_trip_and_survive_damage()
    {
        string dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
        try
        {
            var s = Settings.Load(dir);
            Assert.Null(s.Role);
            s.Role = Role.Pc; s.PeerFingerprint = "AB"; (s.LaptopX, s.LaptopY) = (-1920, 7);
            s.Save();
            var again = Settings.Load(dir);
            Assert.Equal((Role.Pc, "AB", -1920, 7), (again.Role, again.PeerFingerprint, again.LaptopX, again.LaptopY));
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ broken");
            Assert.Null(Settings.Load(dir).Role);
        }
        finally { Directory.Delete(dir, true); }
    }

    sealed class Zone(Action<string[]> dropped) : DropZone("노트북으로", dropped)
    {
        public DragDropEffects Bring(IDataObject data, DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move)
        {
            var e = new DragEventArgs(data, 0, 0, 0, allowed, DragDropEffects.None);
            OnDragEnter(e);
            return e.Effect;
        }
        public void LeaveZone() => OnDragLeave(EventArgs.Empty);
        public void Drop(IDataObject data, DragDropEffects allowed = DragDropEffects.Copy) =>
            OnDragDrop(new DragEventArgs(data, 0, 0, 0, allowed, DragDropEffects.Copy));
    }

    [Fact]
    public void Drop_zone_shows_itself_only_for_files()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                string[]? got = null;
                using var zone = new Zone(p => got = p);
                Assert.Equal(DragDropEffects.None, zone.Bring(With((DataFormats.UnicodeText, "x"))));
                Assert.False(zone.Highlighted);
                var files = With((DataFormats.FileDrop, new[] { "C:\\a.txt" }));
                Assert.Equal(DragDropEffects.Copy, zone.Bring(files)); // the original stays
                Assert.True(zone.Highlighted);
                zone.LeaveZone();
                Assert.False(zone.Highlighted);
                Assert.Equal(DragDropEffects.None, zone.Bring(files, DragDropEffects.Move));
                zone.Drop(files, DragDropEffects.Move);
                Assert.Null(got);
                Assert.False(zone.Highlighted);
                Assert.Equal(DragDropEffects.Copy, zone.Bring(files));
                zone.Drop(files);
                Assert.Equal("C:\\a.txt", Assert.Single(got!));
                Assert.False(zone.Visible);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    [Theory]
    [InlineData(Side.Left, -1920, -200, 132, 1080)]
    [InlineData(Side.Right, -132, -200, 132, 1080)]
    [InlineData(Side.Top, -1920, -200, 1920, 132)]
    [InlineData(Side.Bottom, -1920, 748, 1920, 132)]
    public void Drop_strip_covers_the_monitor_edge(Side side, int x, int y, int w, int h)
    {
        var strip = DropZone.Place(new(-1920, -200, 1920, 1080), side, 132);
        Assert.Equal(new Rectangle(x, y, w, h), strip);
        using var hidden = DropZone.Surface(strip.Size, side, Theme.Light, null);
        using var glow = DropZone.Surface(strip.Size, side, Theme.DarkMode, new(w / 2, h / 2));
        int Alpha(int i) => side switch
        {
            Side.Left => glow.GetPixel(i, 0).A,
            Side.Right => glow.GetPixel(w - 1 - i, 0).A,
            Side.Top => glow.GetPixel(0, i).A,
            _ => glow.GetPixel(0, h - 1 - i).A,
        };
        Assert.Equal(1, hidden.GetPixel(0, 0).A);
        Assert.Equal(1, hidden.GetPixel(w - 1, h - 1).A);
        Assert.True(Alpha(0) > Alpha(32) && Alpha(32) > Alpha(80));
        Assert.InRange(Alpha(131), 1, 3);
    }
}
