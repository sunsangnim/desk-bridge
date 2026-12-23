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
        Assert.False(ClipboardSync.ShouldSend(With((DataFormats.FileDrop, new[] { "C:\\a.txt" }), (DataFormats.UnicodeText, "x"))));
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
    public void Layout_picker_offers_every_free_edge_without_overlap()
    {
        var (screens, slots) = LayoutPicker.Arrange([new(0, 0, 1920, 1080), new(0, -1080, 1920, 1080)], new Size(420, 300));
        Assert.Equal([(0, Side.Left), (0, Side.Right), (0, Side.Bottom), (1, Side.Left), (1, Side.Right), (1, Side.Top)],
            slots.Select(s => (s.Screen, s.Side)));
        var all = screens.Concat(slots.Select(s => s.Bounds)).ToArray();
        var area = new RectangleF(0, 0, 420, 300);
        for (int i = 0; i < all.Length; i++)
        {
            Assert.True(area.Contains(all[i]));
            for (int j = i + 1; j < all.Length; j++) Assert.False(RectangleF.Inflate(all[i], -1, -1).IntersectsWith(all[j]));
        }
    }

    [Fact]
    public void Settings_round_trip_and_survive_damage()
    {
        string dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
        try
        {
            var s = Settings.Load(dir);
            Assert.Null(s.Role);
            s.Role = Role.Pc; s.PeerFingerprint = "AB"; s.Side = Side.Top;
            s.Save();
            var again = Settings.Load(dir);
            Assert.Equal((Role.Pc, "AB", Side.Top), (again.Role, again.PeerFingerprint, again.Side));
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ broken");
            Assert.Null(Settings.Load(dir).Role);
        }
        finally { Directory.Delete(dir, true); }
    }
}
