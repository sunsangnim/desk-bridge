using DeskBridge.Core;

namespace DeskBridge.Win;

/// <summary>Cursor parking and desktop queries on the PC.</summary>
public sealed unsafe class HostPlatform : IHostPlatform, IDisposable
{
    /// <summary>A nearly invisible window under the parked cursor, whose only job is to hide it.</summary>
    sealed class CursorHider : Form
    {
        public CursorHider()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Opacity = 0.01;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80 | 0x8; // no activate, tool window, topmost
                return p;
            }
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x20) // WM_SETCURSOR
            {
                Native.SetCursor(0);
                m.Result = 1;
                return;
            }
            base.WndProc(ref m);
        }
    }

    readonly CursorHider _hider = new();
    volatile bool _pinned;
    Point _pin;

    /// <summary>Create on the UI thread.</summary>
    public HostPlatform()
    {
        _ = _hider.Handle;
        RefreshPin();
    }

    public Point PinPoint => _pin;

    public void RefreshPin()
    {
        var b = Screen.PrimaryScreen!.Bounds;
        _pin = new(b.X + b.Width / 2, b.Y + b.Height / 2);
    }

    public void PinCursor()
    {
        _pinned = true;
        Native.SetCursorPos(_pin.X, _pin.Y);
        _hider.BeginInvoke(UpdateHider);
    }

    public void RestoreCursor(Point p)
    {
        _pinned = false;
        Native.SetCursorPos(p.X, p.Y);
        _hider.BeginInvoke(UpdateHider);
    }

    void UpdateHider()
    {
        if (_pinned) _hider.Bounds = new Rectangle(_pin.X - 8, _pin.Y - 8, 16, 16);
        _hider.Visible = _pinned;
    }

    public static bool IsBrowser(string? exe) => Path.GetFileNameWithoutExtension(exe)?.ToLowerInvariant()
        is "chrome" or "msedge" or "firefox" or "whale" or "brave" or "opera" or "vivaldi";

    /// <summary>The exe of a process, or null when Windows will not say.</summary>
    public static string? ProcessPath(uint id)
    {
        nint process = Native.OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return null;
        try
        {
            char* buffer = stackalloc char[1024];
            int length = 1024;
            return Native.QueryFullProcessImageNameW(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally { Native.CloseHandle(process); }
    }

    /// <summary>
    /// Whether any monitor shows a full-screen app. The active window alone is not enough:
    /// a video keeps playing in full screen while the user clicks something on another monitor.
    /// </summary>
    public bool IsFullscreenAppVisible(bool exceptBrowsers)
    {
        if (IsFullscreen(Native.GetForegroundWindow(), exceptBrowsers)) return true;
        foreach (var screen in Screen.AllScreens)
        {
            var b = screen.Bounds;
            nint shown = Native.WindowFromPoint(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            if (IsFullscreen(Native.GetAncestor(shown, 2), exceptBrowsers)) return true; // 2: the top-level window
        }
        return false;
    }

    static bool IsFullscreen(nint hwnd, bool exceptBrowsers)
    {
        if (hwnd == 0 || !Native.GetWindowRect(hwnd, out var r)) return false;
        if ((Native.GetWindowLongW(hwnd, -16) & 0x00C00000) == 0x00C00000) return false; // has a title bar
        char* buffer = stackalloc char[64];
        string name = new(buffer, 0, Native.GetClassNameW(hwnd, buffer, 64));
        if (name is "Progman" or "WorkerW") return false; // the desktop itself
        var screen = Screen.FromHandle(hwnd).Bounds;
        if (!Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(screen)) return false;
        if (!exceptBrowsers) return true;
        Native.GetWindowThreadProcessId(hwnd, out uint id);
        return !IsBrowser(ProcessPath(id));
    }

    public void LockWorkstation() => Native.LockWorkStation();

    public void Dispose() => _hider.Dispose();
}
