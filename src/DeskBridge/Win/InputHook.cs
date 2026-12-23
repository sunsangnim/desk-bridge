using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge.Win;

/// <summary>
/// Global mouse and keyboard hooks on their own thread. Windows waits for each callback,
/// so nothing slow may ever run here.
/// </summary>
sealed unsafe class InputHook : IDisposable
{
    readonly SwitchController _controller;
    readonly Thread _thread;
    readonly TaskCompletionSource _started = new();
    uint _threadId;

    public InputHook(SwitchController controller)
    {
        _controller = controller;
        _thread = new Thread(Run) { IsBackground = true, Name = "Input hook", Priority = ThreadPriority.Highest };
        _thread.Start();
        _started.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Native.PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, 0, 0);
        _thread.Join(1000);
    }

    void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        Native.HookProc mouse = OnMouse, keyboard = OnKeyboard;
        Native.WinEventProc desktopSwitch = (_, _, _, _, _, _, _) =>
        {
            // Lock screen, UAC or Ctrl+Alt+Del: key releases are not seen there.
            _controller.ForceLocal();
            _controller.ForgetHeldKeys();
        };
        nint module = Native.GetModuleHandleW(null);
        nint m = Native.SetWindowsHookExW(14, mouse, module, 0);
        nint k = m == 0 ? 0 : Native.SetWindowsHookExW(13, keyboard, module, 0);
        if (k == 0)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            if (m != 0) Native.UnhookWindowsHookEx(m);
            _started.SetException(error);
            return;
        }
        nint e = Native.SetWinEventHook(0x20, 0x20, 0, desktopSwitch, 0, 0, 0);
        _started.SetResult();

        while (Native.GetMessageW(out _, 0, 0, 0) > 0) { }

        Native.UnhookWindowsHookEx(m);
        Native.UnhookWindowsHookEx(k);
        Native.UnhookWinEvent(e);
        GC.KeepAlive(mouse);
        GC.KeepAlive(keyboard);
        GC.KeepAlive(desktopSwitch);
    }

    nint OnMouse(int code, nint w, nint l)
    {
        if (code == 0)
        {
            var info = (Native.MSLLHOOKSTRUCT*)l;
            short high = (short)(info->Data >> 16);
            bool injected = (info->Flags & 1) != 0;
            bool swallow = (int)w switch
            {
                0x0200 => !injected && _controller.OnMove(new Point(info->Pt.X, info->Pt.Y)),
                0x0201 => _controller.OnButton(1, true),
                0x0202 => _controller.OnButton(1, false),
                0x0204 => _controller.OnButton(2, true),
                0x0205 => _controller.OnButton(2, false),
                0x0207 => _controller.OnButton(3, true),
                0x0208 => _controller.OnButton(3, false),
                0x020B => _controller.OnButton((byte)(3 + high), true),
                0x020C => _controller.OnButton((byte)(3 + high), false),
                0x020A => _controller.OnWheel(high, false),
                0x020E => _controller.OnWheel(high, true),
                _ => false,
            };
            if (swallow) return 1;
        }
        return Native.CallNextHookEx(0, code, w, l);
    }

    nint OnKeyboard(int code, nint w, nint l)
    {
        if (code == 0)
        {
            var info = (Native.KBDLLHOOKSTRUCT*)l;
            bool extended = (info->Flags & 1) != 0, down = (info->Flags & 0x80) == 0;
            if (_controller.OnKey((ushort)info->Vk, (ushort)info->Scan, extended, down)) return 1;
        }
        return Native.CallNextHookEx(0, code, w, l);
    }
}
