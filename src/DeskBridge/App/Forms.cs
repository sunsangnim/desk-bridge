using System.Net.NetworkInformation;
using System.Net.Sockets;
using DeskBridge.Net;

namespace DeskBridge.App;

/// <summary>A small window that stacks its controls and sizes itself to them.</summary>
public abstract class StackForm : Form
{
    readonly FlowLayoutPanel _stack = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(20),
    };

    protected StackForm(string title)
    {
        Text = title;
        Font = new Font("맑은 고딕", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_stack);
    }

    protected T Add<T>(T control) where T : Control
    {
        control.Margin = new Padding(0, 0, 0, 12);
        _stack.Controls.Add(control);
        return control;
    }

    protected Label AddText(string text, bool bold = false) => Add(new Label
    {
        Text = text, AutoSize = true, MaximumSize = new Size(420, 0),
        Font = bold ? new Font(Font.FontFamily, 13, FontStyle.Bold) : Font,
    });

    protected Button AddButton(string text, Action click)
    {
        var button = Add(new Button { Text = text, AutoSize = true, MinimumSize = new Size(420, 40) });
        button.Click += (_, _) => click();
        return button;
    }
}

public sealed class RoleForm : StackForm
{
    public Role? Chosen { get; private set; }

    public RoleForm() : base("Desk Bridge")
    {
        AddText("이 기기는 어느 쪽인가요?", bold: true);
        AddText("키보드와 마우스가 꽂혀 있는 쪽이 '컴퓨터'예요. 다른 기기에서도 이 프로그램을 실행해 반대쪽을 골라 주세요.");
        AddButton("컴퓨터 (키보드와 마우스가 있는 쪽)", () => Choose(Role.Pc));
        AddButton("노트북 (조작을 받을 쪽)", () => Choose(Role.Laptop));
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
    public ShowCodeForm(string code, string address) : base("노트북 등록")
    {
        AddText("컴퓨터에서 아래 내용을 입력하세요", bold: true);
        AddText("주소");
        Add(ReadOnlyBox(address));
        AddText("등록 코드");
        Add(ReadOnlyBox(code));
        AddText("코드는 5분 동안 한 번만 쓸 수 있어요. 등록이 끝나면 이 창은 저절로 닫혀요.");
    }

    static TextBox ReadOnlyBox(string text) => new()
    {
        Text = text, ReadOnly = true, Width = 420, TextAlign = HorizontalAlignment.Center,
        Font = new Font("Consolas", 16, FontStyle.Bold), TabStop = false,
    };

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
        AddText("노트북에 보이는 내용을 입력하세요", bold: true);
        AddText("노트북에서도 Desk Bridge를 실행하고 '노트북'을 고르면 주소와 코드가 나와요.");
        AddText("주소 (예: 192.168.0.12)");
        var address = Add(new TextBox { Width = 420 });
        AddText("등록 코드 16자리");
        var code = Add(new TextBox { Width = 420, CharacterCasing = CharacterCasing.Upper });
        var status = AddText("");
        Button button = null!;
        button = AddButton("등록", async () =>
        {
            if (address.Text.Trim().Length == 0 || Pairing.Normalize(code.Text).Length != 16)
            {
                status.Text = "주소와 코드 16자리를 모두 입력해 주세요.";
                return;
            }
            button.Enabled = false;
            status.Text = "노트북에 연결하는 중이에요...";
            try
            {
                await pair(address.Text.Trim(), code.Text);
                if (!IsDisposed) Close();
            }
            catch (PairingException e)
            {
                if (!IsDisposed) (status.Text, button.Enabled) = (e.Message, true);
            }
        });
        AcceptButton = button;
    }
}
