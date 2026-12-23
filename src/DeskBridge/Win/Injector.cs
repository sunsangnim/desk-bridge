using DeskBridge.Core;

namespace DeskBridge.Win;

/// <summary>Replays input on the laptop with SendInput.</summary>
public sealed unsafe class Injector : IInjector
{
    const uint Extended = 1, KeyUp = 2, Unicode = 4, ScanCode = 8;

    public Point CursorPosition
    {
        get
        {
            Native.GetCursorPos(out var p);
            return new(p.X, p.Y);
        }
    }

    /// <summary>Pixel to SendInput's 0..65535 range, rounded up so Windows' own rounding lands on the same pixel.</summary>
    public static int ToAbsolute(int pos, int origin, int size) => (int)(((long)(pos - origin) * 65536 + size - 1) / size);

    public void MoveTo(Point p)
    {
        var v = SystemInformation.VirtualScreen;
        Mouse(0x0001 | 0x4000 | 0x8000, 0, ToAbsolute(p.X, v.X, v.Width), ToAbsolute(p.Y, v.Y, v.Height));
    }

    public void Button(byte button, bool down)
    {
        switch (button)
        {
            case 1: Mouse(down ? 0x0002u : 0x0004u); break;
            case 2: Mouse(down ? 0x0008u : 0x0010u); break;
            case 3: Mouse(down ? 0x0020u : 0x0040u); break;
            case 4 or 5: Mouse(down ? 0x0080u : 0x0100u, button - 3); break;
        }
    }

    public void Wheel(int delta, bool horizontal) => Mouse(horizontal ? 0x1000u : 0x0800u, delta);

    public void Key(KeyInput key)
    {
        var (vk, scan, flags) = KeyFlags(key);
        var input = new Native.INPUT { Type = 1 };
        input.U.Key = new() { Vk = vk, Scan = scan, Flags = flags | (key.Down ? 0 : KeyUp) };
        Native.SendInput(1, &input, sizeof(Native.INPUT));
    }

    /// <summary>
    /// Scan codes suit games and shortcuts best. Hangul, Hanja, Pause and NumLock go by virtual key,
    /// because their scan codes mean different things on different keyboard types.
    /// </summary>
    public static (ushort Vk, ushort Scan, uint Flags) KeyFlags(KeyInput key)
    {
        if (key.Vk == 0xE7) return (0, key.Scan, Unicode);
        uint extended = key.Extended ? Extended : 0;
        return key.Scan == 0 || key.Vk is 0x13 or 0x15 or 0x19 or 0x90
            ? (key.Vk, key.Scan, extended)
            : ((ushort)0, key.Scan, extended | ScanCode);
    }

    static void Mouse(uint flags, int data = 0, int dx = 0, int dy = 0)
    {
        var input = new Native.INPUT { Type = 0 };
        input.U.Mouse = new() { Dx = dx, Dy = dy, Data = (uint)data, Flags = flags };
        Native.SendInput(1, &input, sizeof(Native.INPUT));
    }
}
