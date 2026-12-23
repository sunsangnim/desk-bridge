namespace DeskBridge.Core;

public interface IInjector
{
    Point CursorPosition { get; }
    void MoveTo(Point p);
    void Button(byte button, bool down);
    void Wheel(int delta, bool horizontal);
    void Key(KeyInput key);
}

/// <summary>Applies the PC's input on the laptop and notices when the cursor goes back over the edge.</summary>
public sealed class InputReceiver(IInjector injector, Func<Rectangle> bounds, Action<Message> send)
{
    readonly object _lock = new();
    readonly Dictionary<ushort, KeyInput> _keys = [];
    readonly HashSet<byte> _buttons = [];
    bool _active;
    int _session;
    Side _side;

    /// <summary>The PC stopped controlling this laptop. Raised while locked, so hand the work over.</summary>
    public event Action? Ended;

    /// <summary>Something is being dragged against the PC's edge, at this point; null when the button is let go. Raised while locked.</summary>
    public event Action<(Point At, Side Side)?>? DragAtEdge;
    bool _dragAtEdge;

    /// <summary>The PC is controlling this laptop right now.</summary>
    public bool IsActive { get { lock (_lock) return _active; } }

    public void Handle(Message message)
    {
        lock (_lock)
        {
            if (message is Enter enter)
            {
                Release();
                (_active, _session, _side) = (true, enter.Session, enter.Side);
                injector.MoveTo(EdgeMap.PointAt(bounds(), enter.Side, enter.Ratio));
                return;
            }
            if (!_active) return;
            switch (message)
            {
                case ReleaseAll: Release(); break;
                case MouseMove m: Move(m); break;
                case MouseWheel m: injector.Wheel(m.Delta, m.Horizontal); break;
                case MouseButton m:
                    if (m.Down) _buttons.Add(m.Button); else _buttons.Remove(m.Button);
                    injector.Button(m.Button, m.Down);
                    if (m is { Button: MouseButton.Left, Down: false }) EndDrag();
                    break;
                case KeyInput m:
                    if (m.Down) _keys[m.Vk] = m; else _keys.Remove(m.Vk);
                    injector.Key(m);
                    break;
            }
        }
    }

    /// <summary>End the session and let go of everything, for example when the connection drops.</summary>
    public void Reset()
    {
        lock (_lock) Release();
    }

    void Move(MouseMove m)
    {
        var area = bounds();
        var at = injector.CursorPosition;
        var target = new Point(at.X + m.Dx, at.Y + m.Dy);
        var clamped = EdgeMap.Clamp(area, target);
        // Slide along the edge first, so a diagonal push into a corner still counts.
        var pushed = _side is Side.Left or Side.Right ? target with { Y = clamped.Y } : target with { X = clamped.X };
        bool beyond = EdgeMap.IsBeyond(area, _side, pushed);
        if (beyond && !_dragAtEdge && _buttons.Contains(MouseButton.Left))
        {
            _dragAtEdge = true;
            DragAtEdge?.Invoke((clamped, _side));
        }
        if (beyond && _buttons.Count == 0)
        {
            float ratio = EdgeMap.Ratio(area, _side, pushed);
            Release();
            send(new Leave(_session, ratio));
            return;
        }
        injector.MoveTo(clamped);
    }

    void EndDrag()
    {
        if (!_dragAtEdge) return;
        _dragAtEdge = false;
        DragAtEdge?.Invoke(null);
    }

    void Release()
    {
        bool wasActive = _active;
        _active = false;
        foreach (var key in _keys.Values) injector.Key(key with { Down = false });
        foreach (var button in _buttons) injector.Button(button, false);
        _keys.Clear();
        _buttons.Clear();
        EndDrag();
        if (wasActive) Ended?.Invoke();
    }
}
