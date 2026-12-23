namespace DeskBridge.App;

/// <summary>The PC's settings. Every change applies at once.</summary>
public sealed class SettingsForm : StackForm
{
    readonly LayoutPicker _picker;

    public SettingsForm(Settings settings, bool autoStart, Action<bool> setAutoStart, Action apply) : base("Desk Bridge 설정")
    {
        AddText("노트북 위치", bold: true);
        AddText("노트북을 끌어서 실제 놓인 자리에 맞추세요. 초록색 선이 있는 화면 끝으로 마우스를 밀면 넘어가요.");
        _picker = Add(new LayoutPicker { Size = new Size(420, 320) });
        _picker.Moved += laptop =>
        {
            (settings.LaptopX, settings.LaptopY) = (laptop.X, laptop.Y);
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

    public void ShowLayout(Rectangle[] screens, int primary, Rectangle laptop) => _picker.SetLayout(screens, primary, laptop);
}
