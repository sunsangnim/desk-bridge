using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>The PC's main window. Every change applies at once.</summary>
public sealed class SettingsForm : StackForm
{
    readonly StatusHeader _header;
    readonly LayoutPicker _picker;

    public SettingsForm(Settings settings, bool autoStart, Action<bool> setAutoStart, Action apply, Action pair) : base("Desk Bridge")
    {
        _header = AddHeader();

        var place = AddCard("노트북 위치");
        AddText("끌어서 실제 놓인 자리에 맞추세요. 주황색 선으로 넘어가요.", place, muted: true);
        _picker = Add(new LayoutPicker(Theme) { Size = new Size(CardWidth, 260) }, place);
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
        AddToggle(behavior, "전체 화면일 때 넘어가지 않기", "게임할 때 실수로 넘어가는 걸 막아요", settings.BlockInFullscreen, on =>
        {
            settings.BlockInFullscreen = on;
            apply();
        });
        AddToggle(behavior, "브라우저 전체 화면에서는 넘어가기", "위 설정을 켜도 영상을 보면서 노트북을 쓸 수 있어요", settings.AllowBrowserFullscreen, on =>
        {
            settings.AllowBrowserFullscreen = on;
            apply();
        });
        AddToggle(behavior, "윈도우 시작할 때 자동 실행", "노트북이 켜지면 알아서 연결돼요", autoStart, setAutoStart);
        AddToggle(behavior, "새 버전이 나오면 알려주기", "하루에 한 번 깃허브에서 확인해요", settings.CheckForUpdates, on =>
        {
            settings.CheckForUpdates = on;
            settings.Save();
        });

        AddButton(null, "다른 노트북 등록", pair);
        AddText($"Ctrl+Alt+Home을 누르면 언제든 컴퓨터로 돌아와요.  ·  버전 {AppVersion.Text}", muted: true);
        Finish();
    }

    public void ShowLayout(Rectangle[] screens, int primary, Rectangle laptop) => _picker.SetLayout(screens, primary, laptop);

    public void SetStatus(bool connected, bool remote, string? peer) => _header.Set(
        !connected ? "연결 안 됨" : remote ? "노트북 조작 중" : "연결됨",
        connected ? peer ?? "노트북" : peer is null ? "아직 등록된 노트북이 없어요" : $"{peer}이(가) 켜지면 자동으로 연결돼요", connected);
}
