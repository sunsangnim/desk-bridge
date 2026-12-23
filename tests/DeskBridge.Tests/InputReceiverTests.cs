using System.Drawing;
using DeskBridge.Core;

namespace DeskBridge.Tests;

public class InputReceiverTests
{
    sealed class Injector : IInjector
    {
        public Point Cursor;
        public List<Message> Log = [];
        public Point CursorPosition => Cursor;
        public void MoveTo(Point p) => Cursor = p;
        public void Button(byte b, bool down) => Log.Add(new MouseButton(b, down));
        public void Wheel(int delta, bool h) => Log.Add(new MouseWheel(delta, h));
        public void Key(KeyInput k) => Log.Add(k);
    }

    readonly Injector _i = new();
    readonly List<Message> _sent = [];
    readonly InputReceiver _r;

    public InputReceiverTests() => _r = new InputReceiver(_i, () => new Rectangle(0, 0, 2560, 1600), _sent.Add);

    [Fact]
    public void Enter_places_cursor_and_moves_apply()
    {
        _r.Handle(new Enter(1, Side.Right, 0.5f));
        Assert.InRange(_i.Cursor.X, 2550, 2559);
        Assert.InRange(_i.Cursor.Y, 798, 802);
        var p = _i.Cursor;
        _r.Handle(new MouseMove(-10, 4));
        Assert.Equal(new Point(p.X - 10, p.Y + 4), _i.Cursor);
    }

    [Fact]
    public void Passing_the_edge_leaves_and_releases_keys()
    {
        _r.Handle(new Enter(7, Side.Right, 0.5f));
        var key = new KeyInput(0x41, 0x1E, false, true);
        _r.Handle(key);
        _r.Handle(new MouseMove(50, 0));
        var leave = Assert.IsType<Leave>(Assert.Single(_sent));
        Assert.Equal(7, leave.Session);
        Assert.Equal(0.5f, leave.Ratio, 0.01);
        Assert.Equal([key, key with { Down = false }], _i.Log);
        _r.Handle(new MouseButton(1, true));
        Assert.Equal(2, _i.Log.Count);
    }

    [Fact]
    public void Dragging_does_not_leave_and_cursor_is_clamped()
    {
        _r.Handle(new Enter(1, Side.Right, 0.5f));
        _r.Handle(new MouseButton(1, true));
        _r.Handle(new MouseMove(50, 5000));
        Assert.Empty(_sent);
        Assert.Equal(new Point(2559, 1599), _i.Cursor);
    }

    [Fact]
    public void Reset_releases_everything_once()
    {
        _r.Handle(new Enter(1, Side.Right, 0.5f));
        _r.Handle(new MouseButton(2, true));
        _r.Handle(new KeyInput(0xA2, 0x1D, false, true));
        _i.Log.Clear();
        _r.Reset(); _r.Reset();
        Assert.Equal(2, _i.Log.Count);
    }

    [Fact]
    public void Input_before_enter_is_ignored()
    {
        _r.Handle(new KeyInput(0x41, 0x1E, false, true));
        Assert.Empty(_i.Log);
    }

    [Fact]
    public void Dragging_against_the_edge_is_reported_once_until_let_go()
    {
        var log = new List<(Point At, Side Side)?>();
        _r.DragAtEdge += log.Add;
        _r.Handle(new Enter(1, Side.Right, 0.5f));
        _r.Handle(new MouseButton(1, true));
        _r.Handle(new MouseMove(50, 0));
        _r.Handle(new MouseMove(50, 0));
        Assert.True(_r.IsActive);
        _r.Handle(new MouseButton(1, false));
        Assert.Equal(2, log.Count);
        Assert.Equal(2559, log[0]!.Value.At.X);
        Assert.Equal(Side.Right, log[0]!.Value.Side);
        Assert.Null(log[1]);
    }
}
