using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;
using DeskBridge.Files;
using DeskBridge.Net;
using DeskBridge.Win;
using Microsoft.Win32;

namespace DeskBridge.App;

/// <summary>The tray icon and everything both roles share.</summary>
abstract class TrayApp : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DeskBridge";

    protected readonly Settings Settings;
    protected readonly X509Certificate2 Identity;
    protected readonly CancellationTokenSource Stop = new();
    protected readonly Control Ui = new(); // for getting back to the UI thread
    protected readonly ContextMenuStrip Menu = new();
    protected volatile Connection? Current;
    protected Task Link = Task.CompletedTask;

    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _status = new() { Enabled = false };
    const long SendAtOnce = 20 * 1024 * 1024; // larger files wait until the mouse goes over

    readonly ClipboardSync _clipboard;
    readonly FileReceiver _files;
    readonly DropZone _dropZone;
    FileOffer? _pendingFiles;
    int _copies; // tells a finished scan whether something else was copied meanwhile
    uint _clipboardAtStart;
    bool _announcedFiles;
    readonly Icon _on = DrawIcon(Color.FromArgb(0, 162, 147)), _off = DrawIcon(Color.SlateGray);

    protected TrayApp(Settings settings, X509Certificate2 identity)
    {
        (Settings, Identity) = (settings, identity);
        _ = Ui.Handle;
        _clipboard = new ClipboardSync((kind, data) => Current?.SendClip(kind, data), OnFilesCopied, Notify);
        _dropZone = new DropZone(settings.Role == Role.Pc ? "노트북으로" : "컴퓨터로", SendDropped);
        _files = new FileReceiver(Program.ReceivedFolder, Program.DownloadsFolder,
            (count, bytes) => Ui.BeginInvoke(() => OnFilesStarted(count, bytes)),
            paths => Ui.BeginInvoke(() => OnFilesReady(paths)),
            paths => Ui.BeginInvoke(() => Notify($"다운로드 폴더에 받았어요: {Path.GetFileName(paths[0])}{(paths.Length > 1 ? $" 외 {paths.Length - 1}개" : "")}")),
            problem => Ui.BeginInvoke(() => Notify(problem)));
        _ = Task.Run(() => FileReceiver.CleanUp(Program.ReceivedFolder, TimeSpan.FromDays(1)));
        Menu.Font = new Font("맑은 고딕", 10);
        Menu.ItemAdded += (_, e) =>
        {
            if (e.Item is ToolStripMenuItem item) item.Padding = new Padding(4, 6, 8, 6);
        };
        Menu.Renderer = new ThemedMenuRenderer(Theme.Current);
        Menu.Opening += (_, _) => Menu.Renderer = new ThemedMenuRenderer(Theme.Current);
        Menu.Items.Add(_status);
        Menu.Items.Add(new ToolStripSeparator());
        _tray = new NotifyIcon { ContextMenuStrip = Menu, Visible = true };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) OnTrayDoubleClick(); };
        ShowStatus("연결 안 됨", false);
    }

    protected abstract void OnTrayDoubleClick();

    /// <summary>Start the exe that is now in our place and leave. The new copy waits for this one to finish.</summary>
    protected void Restart()
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [Updater.AfterUpdateArg, .. Program.DataArgs]) { UseShellExecute = false })?.Dispose();
        ExitThread();
    }

    /// <summary>Call at the end of the subclass constructor, after its own menu items.</summary>
    protected void AddCommonMenu()
    {
        var autoStart = new ToolStripMenuItem("윈도우 시작할 때 자동 실행") { Checked = AutoStart };
        Menu.Opening += (_, _) => autoStart.Checked = AutoStart;
        autoStart.Click += (_, _) => autoStart.Checked = AutoStart = !AutoStart;
        Menu.Items.Add(autoStart);
        Menu.Items.Add("역할 바꾸기", null, (_, _) =>
        {
            Settings.Role = null;
            Settings.PeerFingerprint = null;
            Settings.Save();
            Stop.Cancel(); // the old peer loses access now, not when the message is closed
            MessageBox.Show("프로그램을 끌게요. 다시 실행하면 역할을 고를 수 있어요.", "Desk Bridge");
            ExitThread();
        });
        Menu.Items.Add("종료", null, (_, _) => ExitThread());
    }

    void OnFilesCopied(string[]? paths)
    {
        int copy = ++_copies;
        _pendingFiles = null;
        Current?.CancelFiles();
        if (paths is null) return;
        Task.Run(() =>
        {
            try
            {
                var offer = FileOffer.Scan(paths);
                Ui.BeginInvoke(() =>
                {
                    if (copy != _copies) return;
                    _pendingFiles = offer;
                    if (offer.TotalBytes <= SendAtOnce && Current is { PeerTakesFiles: true }) SendPendingFiles();
                });
            }
            catch (FileOfferException e)
            {
                Ui.BeginInvoke(() => { if (copy == _copies && Current is not null) Notify(e.Message); });
            }
        });
    }

    /// <summary>Call from any thread when something is dragged against the edge, and with null when it is let go.</summary>
    protected void OnDragAtEdge((Point At, Side Side)? at) => Ui.BeginInvoke(() =>
    {
        if (at is not { } point) _dropZone.Finish();
        else if (Current is { PeerTakesDrops: true }) _dropZone.Offer(point.At, point.Side);
    });

    void SendDropped(string[] paths) => Task.Run(() =>
    {
        void Problem(string text) => Ui.BeginInvoke(() => Notify(text));
        try
        {
            var offer = FileOffer.Scan(paths);
            if (Current is { } connection) connection.SendFiles(offer.Messages(toDownloads: true), Problem, dropped: true);
            else Problem("연결이 끊겨서 파일을 보내지 못했어요. 다시 끌어다 놓아 주세요.");
        }
        catch (FileOfferException e) { Problem(e.Message); }
    });

    /// <summary>Call on the UI thread when the mouse goes to the other device.</summary>
    protected void SendPendingFiles()
    {
        if (_pendingFiles is not { } offer || Current is not { } connection) return;
        _pendingFiles = null;
        if (connection.PeerTakesFiles) connection.SendFiles(offer.Messages(), problem => Ui.BeginInvoke(() => Notify(problem)));
        else Notify("파일을 복사하려면 다른 기기의 Desk Bridge도 0.7.0 이상이어야 해요.");
    }

    void OnFilesStarted(int count, long bytes)
    {
        _clipboardAtStart = ClipboardSync.ChangeCount;
        _announcedFiles = bytes > SendAtOnce;
        if (_announcedFiles) Notify($"파일을 받는 중이에요({bytes / 1024 / 1024}MB). 끝나면 알려줄게요.");
    }

    void OnFilesReady(string[] paths)
    {
        if (ClipboardSync.ChangeCount != _clipboardAtStart)
        {
            if (_announcedFiles) Notify("받는 동안 다른 걸 복사해서 파일은 붙여넣기에 넣지 않았어요.");
            return; // the newer copy wins
        }
        _clipboard.ApplyFiles(paths);
        if (_announcedFiles) Notify("파일을 다 받았어요. 이제 붙여넣으면 돼요.");
    }

    protected void OnConnected(Connection connection)
    {
        connection.Received += _files.Handle;
        connection.ClipReceived += (kind, data) => Ui.BeginInvoke(() => _clipboard.Apply(kind, data));
        Current = connection;
        Ui.BeginInvoke(() => ShowStatus("연결됨", true));
    }

    protected void OnDisconnected()
    {
        _files.Reset();
        Current = null;
        Ui.BeginInvoke(() => ShowStatus("연결 안 됨", false));
    }

    protected void ShowStatus(string text, bool connected)
    {
        _status.Text = text;
        _tray.Text = $"Desk Bridge - {text}";
        _tray.Icon = connected ? _on : _off;
        StatusChanged();
    }

    /// <summary>Update the open window, if any. Runs on the UI thread.</summary>
    protected virtual void StatusChanged() { }

    /// <param name="reopen">Makes the window again in the new colors. Runs after the click that chose them is done.</param>
    protected void SetTheme(ThemeMode mode, Action reopen)
    {
        Settings.Theme = Theme.Mode = mode;
        Settings.Save();
        Ui.BeginInvoke(reopen);
    }

    protected void Notify(string text)
    {
        if (!Program.Testing) _tray.ShowBalloonTip(5000, "Desk Bridge", text, ToolTipIcon.Info); // tests run on a desktop in use
    }

    protected static bool AutoStart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string value && value == $"\"{Environment.ProcessPath}\"";
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

    static Icon DrawIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            Draw.Fill(g, new(1, 4, 21, 17), 4, color, Color.White, 1.5f);
            Draw.Fill(g, new(13, 12, 18, 14), 3, color, Color.White, 2);
            Draw.Fill(g, new(10, 27, 22, 3), 1.5f, Color.White);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        _tray.Visible = false;
        Stop.Cancel();
        Link.Wait(TimeSpan.FromSeconds(2)); // lets held keys be released
        _clipboard.Dispose();
        _dropZone.Dispose();
        _tray.Dispose();
        base.ExitThreadCore();
    }
}

sealed class PcApp : TrayApp
{
    readonly HostPlatform _platform = new();
    readonly SwitchController _controller;
    readonly InputHook _hook;
    readonly ClientLink _link;
    SettingsForm? _settingsForm;
    readonly ReleaseChecker _releases = new();
    UpdateForm? _updateForm;
    EnterCodeForm? _form;

    public PcApp(Settings settings, X509Certificate2 identity) : base(settings, identity)
    {
        _controller = new SwitchController(_platform, m => Current?.Send(m));
        _controller.RemoteChanged += remote =>
        {
            if (Current is { } connection) connection.KeepAwake = remote;
            if (remote) Ui.BeginInvoke(SendPendingFiles);
            Ui.BeginInvoke(() =>
            {
                if (Current is not null) ShowStatus(remote ? "노트북 조작 중 (Ctrl+Alt+Home: 돌아오기)" : "연결됨", true);
            });
        };
        _controller.DragAtEdge += OnDragAtEdge;
        ApplyLayout();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        Menu.Items.Add("열기", null, (_, _) => ShowSettings());
        Menu.Items.Add("노트북 등록...", null, (_, _) => ShowPairing());
        Menu.Items.Add("업데이트 확인", null, async (_, _) => await CheckForUpdate(asked: true));
        AddCommonMenu();

        _hook = new InputHook(_controller);
        _link = new ClientLink(identity, Peer, settings.Port);
        _link.Connected += c =>
        {
            c.Received += m =>
            {
                if (m is Leave leave) _controller.OnPeerLeave(leave.Session, leave.Ratio);
                else if (m is UpdateFailed problem) Ui.BeginInvoke(() =>
                {
                    Settings.LastUpdateProblem = $"{DateTime.Now:yyyy-MM-dd HH:mm} {AppVersion.Text}: {problem.Reason}";
                    Settings.Save();
                    Notify($"노트북 업데이트를 못 했어요. {problem.Reason} 지금 버전으로 계속 연결돼요.");
                });
            };
            OnConnected(c);
            _controller.SetConnected(true);
            if (c.PeerWantsUpdate) _ = Task.Run(() =>
            {
                if (Updater.Offer(c, Environment.ProcessPath!)) Ui.BeginInvoke(() => Notify("노트북을 새 버전으로 업데이트하고 있어요. 끝나면 잠깐 끊겼다가 다시 연결돼요."));
            });
        };
        _link.Disconnected += () =>
        {
            _controller.SetConnected(false);
            OnDisconnected();
        };
        Link = Task.Run(() => _link.RunAsync(Stop.Token));
        if (settings.PeerFingerprint is null) ShowPairing();

        if (Program.AfterUpdate) Notify($"{AppVersion.Text} 버전으로 업데이트했어요.");
        _ = Task.Run(async () =>
        {
            Updater.CleanUp(Environment.ProcessPath!);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), Stop.Token); // let sign-in and Wi-Fi settle
                using var daily = new PeriodicTimer(TimeSpan.FromDays(1));
                do
                {
                    if (Settings.CheckForUpdates) Ui.BeginInvoke(async () => await CheckForUpdate(asked: false));
                }
                while (await daily.WaitForNextTickAsync(Stop.Token));
            }
            catch (OperationCanceledException) { }
        });
    }

    async Task CheckForUpdate(bool asked)
    {
        var release = await _releases.FindNewerAsync(AppVersion.Text, Stop.Token);
        if (Stop.IsCancellationRequested) return;
        if (release is null)
        {
            if (asked) Notify($"새 버전을 찾지 못했어요. 지금 버전은 {AppVersion.Text}이에요.");
            return;
        }
        if (!asked && release.Version == Settings.SkippedVersion) return;
        if (_updateForm is { IsDisposed: false }) { _updateForm.Activate(); return; }
        _updateForm = new UpdateForm(release, (progress, ct) => Install(release, progress, ct), () =>
        {
            Settings.SkippedVersion = release.Version;
            Settings.Save();
        });
        _updateForm.Show();
    }

    async Task<string?> Install(Release release, Action<int> progress, CancellationToken ct)
    {
        string exe = Environment.ProcessPath!;
        var result = await Task.Run(async () =>
        {
            if (await _releases.DownloadAsync(release, exe, progress, ct) is not { } file) return "받지 못했어요. 인터넷 연결을 확인하고 다시 시도해 주세요.";
            if (ct.IsCancellationRequested)
            {
                Updater.TryDelete(file);
                return "취소했어요.";
            }
            return Updater.Swap(exe, file, f => Updater.SelfTest(f, release.Version, Program.DataArgs)) is { } problem ? $"{problem} 지금 버전을 그대로 써요." : null;
        });
        if (result is null) Restart();
        return result;
    }

    (string[], string)? Peer()
    {
        if (Settings is not { PeerFingerprint: { } fingerprint, PeerAddress: { } address }) return null;
        return (new[] { address, Settings.PeerName }.OfType<string>().Distinct().ToArray(), fingerprint);
    }

    void ShowPairing()
    {
        if (_form is { IsDisposed: false }) { _form.Activate(); return; }
        _form = new EnterCodeForm(async (address, code) =>
        {
            var (fingerprint, name) = await ClientLink.PairAsync(address, Settings.Port, code, Identity, Environment.MachineName, Stop.Token);
            (Settings.PeerAddress, Settings.PeerName, Settings.PeerFingerprint) = (address, name, fingerprint);
            Settings.Save();
            _link.Drop(); // reconnect as the new pair
            Notify($"{name} 등록이 끝났어요. 곧 연결돼요.");
        });
        _form.Show();
    }

    protected override void OnTrayDoubleClick() => ShowSettings();

    void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false }) { _settingsForm.Activate(); return; }
        OpenSettings();
    }

    void OpenSettings()
    {
        var old = _settingsForm;
        _settingsForm = new SettingsForm(Settings, AutoStart, on => AutoStart = on, () =>
        {
            Settings.Save();
            ApplyLayout();
        }, ShowPairing, mode => SetTheme(mode, OpenSettings));
        ApplyLayout();
        StatusChanged();
        if (old is { IsDisposed: false }) { _settingsForm.Replace(old); return; }
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    protected override void StatusChanged()
    {
        if (_settingsForm is { IsDisposed: false }) _settingsForm.SetStatus(Current is not null, _controller.IsRemote, Settings.PeerFingerprint is null ? null : Settings.PeerName);
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Ui.BeginInvoke(ApplyLayout);

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        _controller.ForceLocal();
        _controller.ForgetHeldKeys();
    }

    void ApplyLayout()
    {
        _platform.RefreshPin();
        var screens = Screen.AllScreens;
        var bounds = screens.Select(s => s.Bounds).ToArray();
        // The laptop's own resolution does not matter here: heights are passed on as ratios.
        var size = Screen.PrimaryScreen!.Bounds.Size;
        Point at;
        if (Settings is { LaptopX: { } x, LaptopY: { } y })
        {
            at = new(x, y);
        }
        else
        {
            var edge = (screens.FirstOrDefault(s => s.DeviceName == Settings.EdgeScreen) ?? screens.MinBy(s => s.Bounds.Top)!).Bounds;
            at = Placement.Beside(edge, Settings.Side, size);
        }
        // Not saved, so unplugging a monitor for a while does not lose the chosen place.
        var laptop = Placement.Snap(bounds, new Rectangle(at, size), 0);
        _controller.SetLayout(bounds, laptop);
        _controller.PointerSpeed = Settings.PointerSpeed / 100.0;
        _controller.BlockInFullscreen = Settings.BlockInFullscreen;
        if (_settingsForm is { IsDisposed: false }) _settingsForm.ShowLayout(bounds, Array.FindIndex(screens, s => s.Primary), laptop);
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _controller.ForceLocal();
        _hook.Dispose();
        base.ExitThreadCore();
        _platform.Dispose();
    }
}

sealed class LaptopApp : TrayApp
{
    readonly HostLink _link;
    readonly InputReceiver _receiver;
    readonly UpdateReceiver _update;
    ShowCodeForm? _form;
    LaptopForm? _window;
    volatile string? _failedUpdate; // tried again only after a restart
    volatile bool _installing;

    public LaptopApp(Settings settings, X509Certificate2 identity) : base(settings, identity)
    {
        Menu.Items.Add("열기", null, (_, _) => ShowWindow());
        Menu.Items.Add("컴퓨터 등록...", null, (_, _) => ShowPairing());
        AddCommonMenu();
        if (!Program.Testing) AllowThroughFirewall(); // before listening, or Windows shows its own, more confusing prompt

        _receiver = new InputReceiver(new Injector(), () => SystemInformation.VirtualScreen, m => Current?.Send(m));
        _receiver.Ended += () => Ui.BeginInvoke(SendPendingFiles);
        _receiver.DragAtEdge += OnDragAtEdge;
        _update = new UpdateReceiver(Environment.ProcessPath!, WantsUpdate, (version, file) => _ = Task.Run(() => Install(version, file)), UpdateFailed);
        _link = new HostLink(identity, Environment.MachineName, () => Settings.PeerFingerprint,
            fingerprint => Ui.Invoke(() => OnPaired(fingerprint)), Program.Testing ? IPAddress.Loopback : IPAddress.Any, settings.Port, WantsUpdate);
        _link.Connected += c =>
        {
            c.Received += _receiver.Handle;
            c.Received += _update.Handle;
            OnConnected(c);
        };
        _link.Disconnected += () =>
        {
            _receiver.Reset();
            _update.Reset();
            OnDisconnected();
        };
        try { _link.Start(); }
        catch (SocketException)
        {
            MessageBox.Show($"포트 {settings.Port}을(를) 다른 프로그램이 쓰고 있어서 연결을 받을 수 없어요.", "Desk Bridge");
            return;
        }
        Link = Task.Run(() => _link.RunAsync(Stop.Token));
        if (settings.PeerFingerprint is null) ShowPairing();

        if (Program.AfterUpdate) Notify($"{AppVersion.Text} 버전으로 업데이트했어요.");
        _ = Task.Run(() => Updater.CleanUp(Environment.ProcessPath!));
    }

    bool WantsUpdate(string version) => !_installing && Updater.IsWanted(version, AppVersion.Text, _failedUpdate);

    void UpdateFailed(string version, string reason)
    {
        _failedUpdate = version;
        Current?.Send(new UpdateFailed(reason)); // the PC is where the user is looking
        Ui.BeginInvoke(() => Notify($"업데이트를 못 해서 지금 버전을 그대로 써요. {reason}"));
    }

    void Install(string version, string file)
    {
        _installing = true;
        string exe = Environment.ProcessPath!;
        while (_receiver.IsActive) Thread.Sleep(500); // not in the middle of someone's work
        if (Updater.Swap(exe, file, f => Updater.SelfTest(f, version, Program.DataArgs)) is { } problem)
        {
            _installing = false;
            UpdateFailed(version, problem);
            return;
        }
        Ui.BeginInvoke(Restart);
    }

    protected override void OnTrayDoubleClick() => ShowWindow();

    void ShowWindow()
    {
        if (_window is { IsDisposed: false }) { _window.Activate(); return; }
        OpenWindow();
    }

    void OpenWindow()
    {
        var old = _window;
        _window = new LaptopForm(AutoStart, on => AutoStart = on, ShowPairing, Settings.Theme, mode => SetTheme(mode, OpenWindow));
        StatusChanged();
        if (old is { IsDisposed: false }) { _window.Replace(old); return; }
        _window.Show();
        _window.Activate();
    }

    protected override void StatusChanged()
    {
        if (_window is { IsDisposed: false }) _window.SetStatus(Current is not null, Settings.PeerFingerprint is not null);
    }

    void OnPaired(string fingerprint)
    {
        Settings.PeerFingerprint = fingerprint;
        Settings.Save();
        _form?.Close();
        Notify("컴퓨터 등록이 끝났어요. 곧 연결돼요.");
    }

    void ShowPairing()
    {
        _form?.Close();
        _form = new ShowCodeForm(() =>
        {
            var pairing = new PairingSession(TimeProvider.System);
            _link.Pairing = pairing;
            return pairing.Code;
        }, ShowCodeForm.LocalAddress());
        _form.FormClosed += (_, _) => _link.Pairing = null;
        _form.Show();
    }

    protected override void ExitThreadCore()
    {
        base.ExitThreadCore();
        _receiver.Reset(); // never leave a key held down after closing
    }

    void AllowThroughFirewall()
    {
        string exe = Environment.ProcessPath!;
        if (Settings.FirewallExe == exe) return;
        MessageBox.Show("컴퓨터가 이 노트북에 연결할 수 있도록 방화벽 규칙을 하나 추가할게요.\n집처럼 '개인'으로 설정된 네트워크에서만 허용돼요.\n\n다음 창에서 '예'를 눌러 주세요.", "Desk Bridge");
        string rule = $"advfirewall firewall add rule name=\"Desk Bridge\" dir=in action=allow protocol=TCP localport={Settings.Port} profile=private remoteip=localsubnet program=\"{exe}\"";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), rule) { WorkingDirectory = Environment.SystemDirectory, Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })!;
            process.WaitForExit();
            if (process.ExitCode == 0)
            {
                Settings.FirewallExe = exe;
                Settings.Save();
                return;
            }
        }
        catch (Win32Exception) { } // the user said no
        Notify("방화벽 규칙을 추가하지 못했어요. 컴퓨터에서 연결이 안 되면 프로그램을 다시 실행해 허용해 주세요.");
    }
}
