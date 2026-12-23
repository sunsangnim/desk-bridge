using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>The PC's main window. Every change applies at once.</summary>
public sealed class SettingsForm : StackForm
{
    readonly StatusHeader _header;
    readonly LayoutPicker _picker;

    public SettingsForm(Settings settings, bool autoStart, Action<bool> setAutoStart, Action apply, Action pair, Action<ThemeMode> setMode) : base("Desk Bridge")
    {
        _header = AddHeader();

        var place = AddCard("노트북 위치");
        _picker = Add(new LayoutPicker(Theme) { Size = new Size(CardWidth, 222) }, place);
        _picker.Moved += laptop =>
        {
            (settings.LaptopX, settings.LaptopY) = (laptop.X, laptop.Y);
            apply();
        };

        var behavior = AddCard();
        var speed = Add(new SliderRow(Theme, "노트북 마우스 속도", settings.PointerSpeed), behavior);
        speed.ValueChanged += value =>
        {
            settings.PointerSpeed = value;
            apply();
        };
        AddToggle(behavior, "전체 화면일 때 넘어가기", !settings.BlockInFullscreen, on =>
        {
            settings.BlockInFullscreen = !on;
            apply();
        });
        AddToggle(behavior, "윈도우 시작할 때 자동 실행", autoStart, setAutoStart);
        AddToggle(behavior, "새 버전이 나오면 알려주기", settings.CheckForUpdates, on =>
        {
            settings.CheckForUpdates = on;
            settings.Save();
        });
        AddThemeChoice(behavior, settings.Theme, setMode);

        AddButton(null, "다른 노트북 등록", pair);
        AddText($"Ctrl+Alt+Home을 누르면 언제든 컴퓨터로 돌아와요.  ·  버전 {AppVersion.Text}", muted: true, size: 9.5f);
        Finish();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        int excess = Height - Screen.FromControl(this).WorkingArea.Height + LogicalToDeviceUnits(16);
        if (excess > 0) _picker.Height = Math.Max(LogicalToDeviceUnits(140), _picker.Height - excess);
    }

    public void ShowLayout(Rectangle[] screens, int primary, Rectangle laptop) => _picker.SetLayout(screens, primary, laptop);

    public void SetStatus(bool connected, bool remote, string? peer) => _header.Set(
        !connected ? "연결 안 됨" : remote ? "노트북 조작 중" : "연결됨",
        connected ? peer ?? "노트북" : peer is null ? "아직 등록된 노트북이 없어요" : $"{peer}이(가) 켜지면 자동으로 연결돼요", connected);
}
