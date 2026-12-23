using DeskBridge.Core;

namespace DeskBridge.App;

/// <summary>Offers a new release and installs it.</summary>
public sealed class UpdateForm : StackForm
{
    readonly CancellationTokenSource _closing = new();

    /// <param name="install">Downloads and installs, reporting percent. Returns what went wrong, or null when the program is about to restart.</param>
    public UpdateForm(Release release, Func<Action<int>, CancellationToken, Task<string?>> install, Action skip) : base("Desk Bridge 업데이트")
    {
        AddText("새 버전이 나왔어요", bold: true, size: 15, gap: 4);
        AddText($"{AppVersion.Text} → {release.Version}  ·  {release.Size / 1024 / 1024}MB", muted: true);
        var card = AddCard("바뀐 내용");
        var notes = Add(new TextBox
        {
            Text = release.Notes.Length > 0 ? release.Notes : "적힌 내용이 없어요.", Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            ScrollBars = ScrollBars.Vertical, Size = new Size(CardWidth, 190), BackColor = Theme.Card, ForeColor = Theme.Text, TabStop = false,
            AccessibleName = "바뀐 내용",
        }, card);
        Theme.ApplyScrollBars(notes);
        var status = AddText("업데이트하면 잠깐 꺼졌다가 다시 켜져요. 노트북도 연결되면 따라서 업데이트돼요.", muted: true);

        FlatButton update = null!, later = null!, never = null!;
        update = AddButton(null, "지금 업데이트", async () =>
        {
            update.Enabled = never.Enabled = false;
            later.Text = "취소";
            (status.Text, status.ForeColor) = ("받는 중이에요...", Theme.Muted);
            string? problem = await install(percent => BeginInvoke(() =>
                status.Text = percent < 100 ? $"받는 중이에요... {percent}%" : "새 버전을 확인하는 중이에요..."), _closing.Token);
            if (IsDisposed || problem is null) return;
            (status.Text, status.ForeColor) = (problem, Theme.Error);
            update.Text = "다시 시도";
            later.Text = "나중에";
            update.Enabled = never.Enabled = true;
        }, primary: true);
        later = AddButton(null, "나중에", Close);
        never = AddButton(null, "이 버전 건너뛰기", () =>
        {
            skip();
            Close();
        });
        AcceptButton = update;
        Finish();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closing.Cancel();
        base.OnFormClosed(e);
    }
}
