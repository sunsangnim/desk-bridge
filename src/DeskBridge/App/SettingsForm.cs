using System.Drawing.Drawing2D;
using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>A small map of the PC's monitors. Click a spot around them to say where the laptop is.</summary>
public sealed class LayoutPicker : Control
{
    static readonly Color Accent = Color.FromArgb(0, 150, 90);

    Rectangle[] _world = [];
    int _primary, _selectedScreen, _hover = -1;
    Side _selectedSide;

    public event Action<int, Side>? Picked;

    public LayoutPicker()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "노트북 위치";
    }

    public void SetLayout(Rectangle[] screens, int primary, int selectedScreen, Side selectedSide)
    {
        (_world, _primary, _selectedScreen, _selectedSide) = (screens, primary, selectedScreen, selectedSide);
        Invalidate();
    }

    /// <summary>Scales the monitors into the area, with a laptop-sized slot at each edge that leads nowhere else.</summary>
    public static (RectangleF[] Screens, (int Screen, Side Side, RectangleF Bounds)[] Slots) Arrange(Rectangle[] screens, Size area)
    {
        float w = screens.Min(s => s.Width) * 0.55f, h = screens.Min(s => s.Height) * 0.6f;
        var slots = new List<(int Screen, Side Side, RectangleF Bounds)>();
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            float cx = s.Left + (s.Width - w) / 2, cy = s.Top + (s.Height - h) / 2;
            foreach (var side in EdgeMap.FreeSides(screens, s))
            {
                slots.Add((i, side, side switch
                {
                    Side.Left => new(s.Left - w, cy, w, h),
                    Side.Right => new(s.Right, cy, w, h),
                    Side.Top => new(cx, s.Top - h, w, h),
                    _ => new(cx, s.Bottom, w, h),
                }));
            }
        }

        var all = slots.Select(s => s.Bounds).Concat(screens.Select(s => (RectangleF)s)).Aggregate(RectangleF.Union);
        const float margin = 4;
        float scale = Math.Min((area.Width - 2 * margin) / all.Width, (area.Height - 2 * margin) / all.Height);
        float left = (area.Width - all.Width * scale) / 2, top = (area.Height - all.Height * scale) / 2;
        RectangleF Map(RectangleF r) => new(left + (r.X - all.X) * scale, top + (r.Y - all.Y) * scale, r.Width * scale, r.Height * scale);
        return (screens.Select(s => Map(s)).ToArray(), slots.Select(s => (s.Screen, s.Side, Map(s.Bounds))).ToArray());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_world.Length == 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (screens, slots) = Arrange(_world, ClientSize);

        for (int i = 0; i < screens.Length; i++)
        {
            var r = RectangleF.Inflate(screens[i], -2, -2);
            using var fill = new SolidBrush(Color.FromArgb(60, 66, 74));
            g.FillRectangle(fill, r);
            Label(g, i == _primary ? "주 모니터" : "모니터", r, Color.White);
        }
        for (int i = 0; i < slots.Length; i++)
        {
            var r = RectangleF.Inflate(slots[i].Bounds, -3, -3);
            if (slots[i].Screen == _selectedScreen && slots[i].Side == _selectedSide)
            {
                using var fill = new SolidBrush(Accent);
                g.FillRectangle(fill, r);
                Label(g, "노트북", r, Color.White);
                continue;
            }
            if (i == _hover)
            {
                using var fill = new SolidBrush(Color.FromArgb(50, Accent));
                g.FillRectangle(fill, r);
            }
            using var pen = new Pen(i == _hover ? Accent : Color.Silver) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    void Label(Graphics g, string text, RectangleF r, Color color) =>
        TextRenderer.DrawText(g, text, Font, Rectangle.Round(r), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

    int SlotAt(Point p) => _world.Length == 0 ? -1 : Array.FindIndex(Arrange(_world, ClientSize).Slots, s => s.Bounds.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(SlotAt(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(-1);
    }

    void SetHover(int slot)
    {
        if (slot == _hover) return;
        _hover = slot;
        Cursor = slot >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int slot = SlotAt(e.Location);
        if (slot < 0) return;
        var picked = Arrange(_world, ClientSize).Slots[slot];
        Picked?.Invoke(picked.Screen, picked.Side);
    }
}

/// <summary>The PC's settings. Every change applies at once.</summary>
public sealed class SettingsForm : StackForm
{
    readonly Settings _settings;
    readonly LayoutPicker _picker;
    Screen[] _screens = [];

    public SettingsForm(Settings settings, bool autoStart, Action<bool> setAutoStart, Action apply) : base("Desk Bridge 설정")
    {
        _settings = settings;
        AddText("노트북 위치", bold: true);
        AddText("노트북이 놓인 자리를 클릭하세요. 그쪽 화면 끝으로 마우스를 밀면 노트북으로 넘어가요.");
        _picker = Add(new LayoutPicker { Size = new Size(420, 260) });
        _picker.Picked += (screen, side) =>
        {
            (settings.EdgeScreen, settings.Side) = (_screens[screen].DeviceName, side);
            apply();
        };

        AddText("노트북 마우스 속도", bold: true);
        var value = AddText($"{settings.PointerSpeed}%");
        var speed = Add(new TrackBar
        {
            Minimum = 5, Maximum = 20, TickFrequency = 5, LargeChange = 1, Width = 420,
            Value = Math.Clamp(settings.PointerSpeed / 10, 5, 20), AccessibleName = "노트북 마우스 속도",
        });
        speed.ValueChanged += (_, _) =>
        {
            settings.PointerSpeed = speed.Value * 10;
            value.Text = $"{settings.PointerSpeed}%";
            apply();
        };

        AddText("동작", bold: true);
        AddCheck("컴퓨터에서 전체 화면 앱을 쓸 때는 넘어가지 않기", settings.BlockInFullscreen, on =>
        {
            settings.BlockInFullscreen = on;
            apply();
        });
        AddCheck("윈도우 시작할 때 자동 실행", autoStart, setAutoStart);
        AddText("바꾸면 바로 적용돼요.");
    }

    void AddCheck(string text, bool on, Action<bool> changed)
    {
        var box = Add(new CheckBox { Text = text, Checked = on, AutoSize = true });
        box.CheckedChanged += (_, _) => changed(box.Checked);
    }

    public void ShowLayout(Screen[] screens, int selected)
    {
        _screens = screens;
        _picker.SetLayout(screens.Select(s => s.Bounds).ToArray(), Array.FindIndex(screens, s => s.Primary), selected, _settings.Side);
    }
}
