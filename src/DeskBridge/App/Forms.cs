using System.Net.NetworkInformation;
using System.Net.Sockets;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.App;

/// <summary>A themed window that stacks headers and cards and sizes itself to them.</summary>
public abstract class StackForm : Form
{
    public const int ContentWidth = 476, CardWidth = ContentWidth - 40;

    protected readonly Theme Theme = Theme.Current;
    readonly FlowLayoutPanel _stack = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(24, 20, 24, 10),
    };

    protected StackForm(string title)
    {
        SuspendLayout();
        Text = title;
        AutoScaleDimensions = new SizeF(96, 96); // sizes below are for 100% display scaling
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("맑은 고딕", 10);
        (BackColor, ForeColor) = (Theme.Window, Theme.Text);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowIcon = false;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_stack);
    }

    /// <summary>Call at the end of the subclass constructor.</summary>
    protected void Finish() => ResumeLayout(true);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected T Add<T>(T control, Card? card = null, int gap = 12) where T : Control
    {
        control.Margin = new Padding(0, 0, 0, gap);
        ((Control?)card ?? _stack).Controls.Add(control);
        return control;
    }

    protected Card AddCard(string? title = null)
    {
        var card = Add(new Card(Theme));
        if (title is not null) AddText(title, card, bold: true, gap: 10);
        return card;
    }

    protected Label AddText(string text, Card? card = null, bool bold = false, bool muted = false, float size = 10, int gap = 10) => Add(new Label
    {
        Text = text, AutoSize = true, UseMnemonic = false,
        MaximumSize = new Size(card is null ? ContentWidth : CardWidth, 0),
        ForeColor = muted ? Theme.Muted : Theme.Text,
        Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
    }, card, gap);

    protected StatusHeader AddHeader() => Add(new StatusHeader(Theme, Font));

    protected FlatButton AddButton(Card? card, string text, Action click, bool primary = false, string? detail = null)
    {
        var button = Add(new FlatButton(Theme, text, primary, detail), card);
        if (card is null) button.Width = ContentWidth;
        button.Click += (_, _) => click();
        return button;
    }

    protected ToggleRow AddToggle(Card card, string text, bool on, Action<bool> changed)
    {
        var row = Add(new ToggleRow(Theme, text, on), card);
        row.CheckedChanged += (_, _) => changed(row.Checked);
        return row;
    }

    /// <summary>Colors are fixed when a window is made, so the owner opens a new one after a change.</summary>
    protected void AddThemeChoice(Card card, ThemeMode mode, Action<ThemeMode> changed) =>
        Add(new ChoiceRow(Theme, "화면 모드", ["시스템", "밝게", "어둡게"], (int)mode), card).IndexChanged += index => changed((ThemeMode)index);

    /// <summary>Show in place of a window that is still open, without jumping around.</summary>
    public void Replace(StackForm old)
    {
        StartPosition = FormStartPosition.Manual;
        Location = old.Location;
        Show();
        old.Close();
        Activate();
        ActiveControl = _stack.Controls.OfType<Card>().SelectMany(c => c.Controls.OfType<ChoiceRow>()).FirstOrDefault();
    }
}

public sealed class RoleForm : StackForm
{
    public Role? Chosen { get; private set; }

    public RoleForm() : base("Desk Bridge")
    {
        AddText("이 기기는 어느 쪽인가요?", bold: true, size: 16, gap: 6);
        AddText("두 기기에서 모두 실행하고 서로 다른 쪽을 골라 주세요.", muted: true);
        AddButton(null, "컴퓨터", () => Choose(Role.Pc), detail: "키보드와 마우스가 있는 쪽이에요");
        AddButton(null, "노트북", () => Choose(Role.Laptop), detail: "컴퓨터의 키보드와 마우스로 조작할 쪽이에요").Laptop = true;
        Finish();
    }

    void Choose(Role role)
    {
        Chosen = role;
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Shown on the laptop: the address and the one-time code.</summary>
public sealed class ShowCodeForm : StackForm
{
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };

    public ShowCodeForm(Func<string> newCode, string address) : base("컴퓨터 등록")
    {
        AddText("컴퓨터에 이 내용을 입력하세요", bold: true, size: 16, gap: 6);
        AddText("컴퓨터에서 Desk Bridge를 실행하면 입력하는 창이 나와요.", muted: true);
        var card = AddCard();
        AddText("주소", card, muted: true, gap: 2);
        AddValue(card, "주소", address);
        AddText("등록 코드", card, muted: true, gap: 2);
        var code = AddValue(card, "등록 코드", newCode());
        var remaining = AddText(" ", card, muted: true);
        DateTime expires = DateTime.UtcNow + PairingSession.Lifetime;
        void Tick()
        {
            var left = expires - DateTime.UtcNow;
            bool valid = left > TimeSpan.Zero;
            remaining.Text = valid ? $"{(int)left.TotalMinutes}:{left.Seconds:00} 남았어요. 한 번만 쓸 수 있어요." : "코드가 만료됐어요. 새 코드를 만들어 주세요.";
            remaining.ForeColor = valid ? Theme.Muted : Theme.Error;
            code.ForeColor = valid ? Theme.Accent : Theme.Muted;
        }
        AddButton(card, "새 코드 만들기", () =>
        {
            code.Text = newCode();
            expires = DateTime.UtcNow + PairingSession.Lifetime;
            Tick();
        });
        AddText("등록이 끝나면 이 창은 저절로 닫혀요.", muted: true);
        Tick();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Finish();
    }

    TextBox AddValue(Card card, string name, string text)
    {
        var box = Add(new TextBox
        {
            Text = text, AccessibleName = name, ReadOnly = true, BorderStyle = BorderStyle.None, Width = CardWidth,
            BackColor = Theme.Card, ForeColor = Theme.Text, Font = new Font("Consolas", 19, FontStyle.Bold),
        }, card);
        box.Select(0, 0);
        return box;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>This device's address on the local network, preferring adapters that lead to a router.</summary>
    public static string LocalAddress()
    {
        var candidates =
            from nic in NetworkInterface.GetAllNetworkInterfaces()
            where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
            let ip = nic.GetIPProperties()
            let hasGateway = ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any))
            from address in ip.UnicastAddresses
            where address.Address.AddressFamily == AddressFamily.InterNetwork
            orderby hasGateway descending
            select address.Address.ToString();
        return candidates.FirstOrDefault() ?? Environment.MachineName;
    }
}

/// <summary>Shown on the PC: asks for the laptop's address and code.</summary>
public sealed class EnterCodeForm : StackForm
{
    public EnterCodeForm(Func<string, string, Task> pair) : base("노트북 등록")
    {
        AddText("노트북에 보이는 내용을 입력하세요", bold: true, size: 16, gap: 6);
        AddText("노트북에서 Desk Bridge를 실행하면 주소와 코드가 나와요.", muted: true);
        var card = AddCard();
        AddText("주소", card, gap: 4);
        var address = Add(new InputBox(Theme, "주소", "192.168.0.12"), card).Box;
        AddText("등록 코드", card, gap: 4);
        var code = Add(new InputBox(Theme, "등록 코드", "XXXX-XXXX-XXXX-XXXX", upper: true), card).Box;
        var status = AddText("", card, muted: true);
        status.Visible = false;
        void Say(string text, bool error)
        {
            (status.Text, status.ForeColor) = (text, error ? Theme.Error : Theme.Muted);
            status.Visible = true;
        }

        FlatButton button = null!;
        button = AddButton(card, "등록", async () =>
        {
            if (address.Text.Trim().Length == 0 || Pairing.Normalize(code.Text).Length != 16)
            {
                Say("주소와 코드 16자리를 모두 입력해 주세요.", true);
                return;
            }
            button.Enabled = false;
            Say("노트북에 연결하는 중이에요...", false);
            try
            {
                await pair(address.Text.Trim(), code.Text);
                if (!IsDisposed) Close();
            }
            catch (PairingException e)
            {
                if (IsDisposed) return;
                Say(e.Message, true);
                button.Enabled = true;
            }
        }, primary: true);
        AcceptButton = button;
        Finish();
    }
}

/// <summary>The laptop's main window.</summary>
public sealed class LaptopForm : StackForm
{
    readonly StatusHeader _header;

    public LaptopForm(bool autoStart, Action<bool> setAutoStart, Action pair, ThemeMode mode, Action<ThemeMode> setMode) : base("Desk Bridge")
    {
        _header = AddHeader();
        var card = AddCard();
        AddToggle(card, "윈도우 시작할 때 자동 실행", autoStart, setAutoStart);
        AddThemeChoice(card, mode, setMode);
        AddButton(card, "컴퓨터 등록 코드 보기", pair, primary: true);
        AddText("노트북 위치와 마우스 속도는 컴퓨터의 Desk Bridge에서 바꿔요.", muted: true, size: 9.5f, gap: 4);
        AddText($"버전 {AppVersion.Text}  ·  컴퓨터와 연결되면 자동으로 업데이트돼요.", muted: true, size: 9.5f);
        Finish();
    }

    public void SetStatus(bool connected, bool registered) => _header.Set(connected ? "컴퓨터와 연결됨" : "연결 기다리는 중",
        connected ? "컴퓨터의 키보드와 마우스로 조작할 수 있어요" : registered ? "컴퓨터에서 Desk Bridge가 켜지면 자동으로 연결돼요" : "아직 등록된 컴퓨터가 없어요", connected);
}
