using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DeskBridge.App;

namespace DeskBridge.Tests;

public class SettingsFormTests
{
    [DllImport("user32")] static extern nint SendMessageW(nint hwnd, uint msg, nint w, nint l);

    [Fact]
    public void Dragging_with_mouse_messages_saves_the_new_place()
    {
        var settings = new Settings();
        int applied = 0;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new SettingsForm(settings, false, _ => { }, () => applied++, () => { })
                {
                    StartPosition = FormStartPosition.Manual, Location = new(-20000, -20000), ShowInTaskbar = false,
                };
                form.ShowLayout([new(0, 0, 1920, 1080), new(0, -1080, 1920, 1080)], 0, new(1920, -1080, 1920, 1080));
                form.Show();
                var picker = form.Controls[0].Controls.OfType<Card>().SelectMany(c => c.Controls.OfType<LayoutPicker>()).Single();
                void Mouse(uint msg, nint buttons, Point world)
                {
                    var p = Point.Round(picker.ToView(world));
                    SendMessageW(picker.Handle, msg, buttons, (p.Y << 16) | (p.X & 0xFFFF));
                }
                Mouse(0x0201, 1, new(2880, -540));
                Mouse(0x0200, 1, new(1000, -400));
                Mouse(0x0200, 1, new(-960, -540));
                Mouse(0x0202, 0, new(-960, -540));
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.Equal(1, applied);
        Assert.Equal((-1920, -1080), (settings.LaptopX, settings.LaptopY));
    }
}
