using System.Drawing;
using DeskBridge.Core;

namespace DeskBridge.Tests;

public class SwitchControllerTests
{
    static readonly Rectangle Upper = new(0, -1080, 1920, 1080), Lower = new(0, 0, 1920, 1080);
    const ushort A = 0x41, LCtrl = 0xA2, LAlt = 0xA4, Home = 0x24, LWin = 0x5B, L = 0x4C;

    sealed class Platform : IHostPlatform
    {
        public bool Fullscreen, Locked;
        public Point? Restored;
        public Point PinPoint => new(960, 540);
        public void PinCursor() => Restored = null;
        public void RestoreCursor(Point p) => Restored = p;
        public bool IsFullscreenAppVisible() => Fullscreen;
        public void LockWorkstation() => Locked = true;
    }

    readonly Platform _platform = new();
    readonly List<Message> _sent = [];
    readonly SwitchController _c;

    public SwitchControllerTests()
    {
        _c = new SwitchController(_platform, _sent.Add);
        _c.SetLayout([Lower, Upper], new Rectangle(-1920, -1080, 1920, 1080));
        _c.SetConnected(true);
    }

    int Cross()
    {
        Assert.True(_c.OnMove(new(-3, -756)));
        Assert.True(_c.IsRemote);
        int id = _sent.OfType<Enter>().Last().Session;
        _sent.Clear();
        return id;
    }

    bool Key(ushort vk, bool down) => _c.OnKey(vk, 1, false, down);

    [Fact]
    public void Upper_left_edge_enters_laptop_right_edge_at_same_height()
    {
        Assert.True(_c.OnMove(new(-3, -756)));
        var e = Assert.IsType<Enter>(Assert.Single(_sent));
        Assert.Equal(Side.Right, e.Side);
        Assert.Equal(0.3f, e.Ratio, 0.01);
    }

    [Theory]
    [InlineData(-3, 500)]    // lower monitor's left edge
    [InlineData(0, -500)]    // touching but not pushing past
    [InlineData(1925, -500)] // other side
    public void Other_positions_do_not_cross(int x, int y)
    {
        Assert.False(_c.OnMove(new(x, y)));
        Assert.False(_c.IsRemote);
    }

    [Fact]
    public void Does_not_cross_when_disconnected_dragging_or_fullscreen()
    {
        _c.SetConnected(false);
        Assert.False(_c.OnMove(new(-3, -500)));
        _c.SetConnected(true);
        _platform.Fullscreen = true;
        Assert.False(_c.OnMove(new(-3, -500)));
        _platform.Fullscreen = false;
        Assert.False(_c.OnButton(1, true));
        Assert.False(_c.OnMove(new(-3, -500)));
        Assert.False(_c.OnButton(1, false));
        Assert.True(_c.OnMove(new(-3, -500)));
    }

    [Fact]
    public void Remote_input_is_swallowed_and_forwarded()
    {
        Cross();
        Assert.True(_c.OnMove(new(965, 530)));
        Assert.True(_c.OnButton(1, true));
        Assert.True(_c.OnWheel(-120, false));
        Assert.True(Key(A, true));
        Assert.Equal([new MouseMove(5, -10), new MouseButton(1, true), new MouseWheel(-120, false), new KeyInput(A, 1, false, true)], _sent);
    }

    [Fact]
    public void Hotkey_returns_and_releases()
    {
        Cross();
        Key(LCtrl, true); Key(LAlt, true); _sent.Clear();
        Assert.True(Key(Home, true));
        Assert.False(_c.IsRemote);
        Assert.IsType<ReleaseAll>(Assert.Single(_sent));
        Assert.NotNull(_platform.Restored);
        Assert.True(Upper.Contains(_platform.Restored!.Value));
        // The PC never saw these go down, so it must not see them go up.
        Assert.True(Key(Home, false)); Assert.True(Key(LCtrl, false)); Assert.True(Key(LAlt, false));
        Assert.Single(_sent);
        Assert.False(Key(A, true));
    }

    [Fact]
    public void Key_held_while_crossing_is_released_on_the_pc()
    {
        Assert.False(Key(LCtrl, true));
        Cross();
        Assert.False(Key(LCtrl, false));
        Assert.Empty(_sent);
    }

    [Fact]
    public void Win_L_locks_pc_and_returns()
    {
        Cross();
        Key(LWin, true);
        Assert.True(Key(L, true));
        Assert.True(_platform.Locked);
        Assert.False(_c.IsRemote);
        Assert.IsType<ReleaseAll>(_sent.Last());
    }

    [Fact]
    public void Peer_leave_restores_at_matching_height()
    {
        int id = Cross();
        _c.OnPeerLeave(id, 0.5f);
        Assert.False(_c.IsRemote);
        Assert.InRange(_platform.Restored!.Value.X, 0, 5);
        Assert.InRange(_platform.Restored!.Value.Y, -542, -538);
    }

    [Fact]
    public void Stale_leave_from_previous_session_is_ignored()
    {
        int old = Cross();
        _c.ForceLocal();
        Cross();
        _c.OnPeerLeave(old, 0.5f);
        Assert.True(_c.IsRemote);
    }

    [Fact]
    public void Late_move_based_on_pin_point_does_not_jump_cursor()
    {
        int id = Cross();
        _c.OnPeerLeave(id, 0.5f);
        Assert.True(_c.OnMove(new(963, 541)));
        Assert.False(_c.OnMove(new(5, -540)));
    }

    [Fact]
    public void Disconnect_returns_to_pc()
    {
        Cross();
        _c.SetConnected(false);
        Assert.False(_c.IsRemote);
        Assert.NotNull(_platform.Restored);
        Assert.False(Key(A, true));
    }

    [Fact]
    public void Pointer_speed_scales_and_keeps_small_movements()
    {
        _c.PointerSpeed = 0.5;
        Cross();
        _c.OnMove(new(961, 540)); // half a pixel: nothing to send yet
        Assert.Empty(_sent);
        _c.OnMove(new(961, 540));
        _c.OnMove(new(950, 560));
        Assert.Equal([new MouseMove(1, 0), new MouseMove(-5, 10)], _sent);
    }

    [Fact]
    public void Fullscreen_block_can_be_turned_off()
    {
        _platform.Fullscreen = true;
        _c.BlockInFullscreen = false;
        Assert.True(_c.OnMove(new(-3, -500)));
    }

    [Fact]
    public void Dragging_against_the_edge_is_reported_once_until_let_go()
    {
        var log = new List<(Point At, Side Side)?>();
        _c.DragAtEdge += log.Add;
        _c.OnButton(1, true);
        _c.OnMove(new(-3, 500)); // not the laptop's edge
        Assert.Empty(log);
        _c.OnMove(new(-3, -500));
        _c.OnMove(new(-4, -490));
        Assert.False(_c.IsRemote);
        _c.OnButton(1, false);
        Assert.Equal([(new Point(-3, -500), Side.Left), null], log);
        _c.OnMove(new(-3, -500));
        Assert.Equal(2, log.Count);
    }
}
