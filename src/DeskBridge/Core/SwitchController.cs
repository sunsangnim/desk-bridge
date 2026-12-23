namespace DeskBridge.Core;

public interface IHostPlatform
{
    /// <summary>Where the cursor is parked while the laptop is being controlled. Movement is measured from here.</summary>
    Point PinPoint { get; }
    void PinCursor();
    void RestoreCursor(Point p);
    bool IsFullscreenAppVisible();
    void LockWorkstation();
}

/// <summary>
/// Decides, on the PC, whether each input belongs to the PC or the laptop.
/// The On* input methods return true when the PC must not see the event.
/// Called from the hook thread and the network thread.
/// </summary>
public sealed class SwitchController(IHostPlatform platform, Action<Message> send)
{
    const ushort VkHome = 0x24, VkL = 0x4C;
    const int ButtonKey = 0x10000; // keeps mouse buttons apart from virtual key codes in _owners

    readonly object _lock = new();
    // Everything physically held, and whether its press went to the laptop. The release must go to the same place.
    readonly Dictionary<int, bool> _owners = [];
    Rectangle[] _screens = [];
    Rectangle _laptop; // where the laptop sits, in the PC's desktop coordinates
    Side _side;        // the laptop's side the cursor went in through
    bool _connected, _remote;
    int _session;
    float _lastRatio = 0.5f;
    Point? _restoredTo;
    double _carryX, _carryY; // movement too small to send yet

    /// <summary>How fast the laptop's cursor moves compared to the PC's.</summary>
    public double PointerSpeed { get; set; } = 1;
    public bool BlockInFullscreen { get; set; } = true;

    public event Action<bool>? RemoteChanged;

    /// <summary>Something is being dragged against the laptop's edge, at this point; null when the button is let go. Raised while locked.</summary>
    public event Action<(Point At, Side Side)?>? DragAtEdge;
    bool _dragAtEdge;

    public bool IsRemote { get { lock (_lock) return _remote; } }

    public void SetLayout(Rectangle[] screens, Rectangle laptop)
    {
        lock (_lock)
        {
            ReturnLocal(_lastRatio, notifyPeer: true);
            (_screens, _laptop) = (screens, laptop);
        }
    }

    public void SetConnected(bool connected)
    {
        lock (_lock)
        {
            if (!connected) ReturnLocal(_lastRatio, notifyPeer: false);
            _connected = connected;
        }
    }

    public void ForceLocal()
    {
        lock (_lock) ReturnLocal(_lastRatio, notifyPeer: true);
    }

    /// <summary>Forget held keys. Used after the lock screen, where releases are not seen.</summary>
    public void ForgetHeldKeys()
    {
        lock (_lock) _owners.Clear();
    }

    public void OnPeerLeave(int session, float ratio)
    {
        lock (_lock)
        {
            if (session == _session) ReturnLocal(ratio, notifyPeer: false);
        }
    }

    public bool OnMove(Point p)
    {
        lock (_lock)
        {
            if (_remote)
            {
                var pin = platform.PinPoint;
                _carryX += (p.X - pin.X) * PointerSpeed;
                _carryY += (p.Y - pin.Y) * PointerSpeed;
                int dx = (int)_carryX, dy = (int)_carryY;
                (_carryX, _carryY) = (_carryX - dx, _carryY - dy);
                if (dx != 0 || dy != 0) send(new MouseMove(dx, dy));
                return true;
            }

            // One move may still have been measured from the pin point; letting it through would throw the cursor back there.
            if (_restoredTo is { } restored)
            {
                _restoredTo = null;
                if (DistanceSquared(p, platform.PinPoint) < DistanceSquared(p, restored)) return true;
            }

            if (!_connected || !_laptop.Contains(p) || _screens.Any(s => s.Contains(p))) return false;
            if (!_dragAtEdge && _owners.TryGetValue(ButtonKey + MouseButton.Left, out bool onLaptop) && !onLaptop && Placement.EntrySide(_screens, _laptop, p) is { } entry)
            {
                _dragAtEdge = true;
                DragAtEdge?.Invoke((p, EdgeMap.Opposite(entry)));
            }
            if (_owners.Any(o => o.Key >= ButtonKey) || (BlockInFullscreen && platform.IsFullscreenAppVisible())) return false;

            if (Placement.EntrySide(_screens, _laptop, p) is not { } side) return false;

            _remote = true;
            _side = side;
            (_carryX, _carryY) = (0, 0);
            _lastRatio = EdgeMap.Ratio(_laptop, _side, p);
            platform.PinCursor();
            send(new Enter(++_session, _side, _lastRatio));
            RemoteChanged?.Invoke(true);
            return true;
        }
    }

    public bool OnButton(byte button, bool down)
    {
        lock (_lock)
        {
            if (_dragAtEdge && button == MouseButton.Left && !down)
            {
                _dragAtEdge = false;
                DragAtEdge?.Invoke(null);
            }
            return Route(ButtonKey + button, down, new MouseButton(button, down));
        }
    }

    public bool OnWheel(int delta, bool horizontal)
    {
        lock (_lock)
        {
            if (_remote) send(new MouseWheel(delta, horizontal));
            return _remote;
        }
    }

    public bool OnKey(ushort vk, ushort scan, bool extended, bool down)
    {
        lock (_lock)
        {
            if (_remote && down)
            {
                bool escape = vk == VkHome && IsHeld(0xA2, 0xA3, 0x11) && IsHeld(0xA4, 0xA5, 0x12);
                bool lockPc = vk == VkL && IsHeld(0x5B, 0x5C);
                if (escape || lockPc)
                {
                    _owners[vk] = true;
                    ReturnLocal(_lastRatio, notifyPeer: true);
                    if (lockPc) platform.LockWorkstation();
                    return true;
                }
            }
            return Route(vk, down, new KeyInput(vk, scan, extended, down));
        }
    }

    bool IsHeld(params int[] keys) => keys.Any(_owners.ContainsKey);

    bool Route(int key, bool down, Message message)
    {
        bool toLaptop;
        if (down)
        {
            if (!_owners.TryGetValue(key, out toLaptop)) _owners[key] = toLaptop = _remote;
        }
        else if (!_owners.Remove(key, out toLaptop))
        {
            return false; // pressed before we were watching, so the PC has it
        }
        if (toLaptop && _remote) send(message);
        return toLaptop;
    }

    void ReturnLocal(float ratio, bool notifyPeer)
    {
        if (!_remote) return;
        _remote = false;
        if (notifyPeer) send(new ReleaseAll());
        var p = Placement.ReturnPoint(_screens, _laptop, _side, ratio);
        platform.RestoreCursor(p);
        _restoredTo = p;
        RemoteChanged?.Invoke(false);
    }

    static long DistanceSquared(Point a, Point b)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
