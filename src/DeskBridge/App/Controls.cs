using System.Drawing.Drawing2D;

namespace DeskBridge.App;

/// <summary>A rounded panel that stacks its controls.</summary>
public sealed class Card : FlowLayoutPanel
{
    readonly Theme _theme;

    public Card(Theme theme)
    {
        _theme = theme;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 14, 16, 6);
        BackColor = theme.Card;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Window);
        Draw.Fill(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), LogicalToDeviceUnits(8), _theme.Card, _theme.Border);
    }
}

/// <summary>Connection state at the top of a window.</summary>
public sealed class StatusHeader : Control
{
    readonly Theme _theme;
    readonly Font _title;
    bool _connected;
    string _detail = "";

    public StatusHeader(Theme theme, Font font)
    {
        _theme = theme;
        Font = font;
        _title = new Font(font.FontFamily, 14, FontStyle.Bold);
        DoubleBuffered = true;
        Size = new Size(StackForm.ContentWidth, 56);
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void Set(string title, string detail, bool connected)
    {
        (Text, _detail, _connected) = (title, detail, connected);
        AccessibleName = $"{title}. {detail}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int dot = LogicalToDeviceUnits(12), left = LogicalToDeviceUnits(30), half = Height / 2;
        var color = _connected ? _theme.Accent : _theme.Muted;
        var circle = new RectangleF(LogicalToDeviceUnits(8), half / 2f - dot / 2f + LogicalToDeviceUnits(2), dot, dot);
        if (_connected) Draw.Fill(e.Graphics, RectangleF.Inflate(circle, dot / 3f, dot / 3f), dot, Color.FromArgb(50, color));
        Draw.Fill(e.Graphics, circle, dot, color);
        TextRenderer.DrawText(e.Graphics, Text, _title, new Rectangle(left, 0, Width - left, half + LogicalToDeviceUnits(2)), _theme.Text, Draw.Line);
        TextRenderer.DrawText(e.Graphics, _detail, Font, new Rectangle(left, half, Width - left, half), _theme.Muted, Draw.Line);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _title.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A row with a label and an on/off switch. The whole row can be clicked.</summary>
public sealed class ToggleRow : CheckBox
{
    readonly Theme _theme;
    readonly string _detail;
    bool _hover;

    public ToggleRow(Theme theme, string text, string detail, bool on)
    {
        (_theme, _detail) = (theme, detail);
        Text = AccessibleName = text;
        AccessibleDescription = detail;
        Checked = on;
        AutoSize = false;
        Size = new Size(StackForm.CardWidth, 46);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Card);
        int w = LogicalToDeviceUnits(40), h = LogicalToDeviceUnits(20), textWidth = Width - w - LogicalToDeviceUnits(16);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, textWidth, Height / 2), _theme.Text, Draw.Line);
        using (var small = new Font(Font.FontFamily, Font.Size - 1))
            TextRenderer.DrawText(g, _detail, small, new Rectangle(0, Height / 2, textWidth, Height / 2), _theme.Muted, Draw.Line);

        var track = new RectangleF(Width - w - 1.5f, (Height - h) / 2f, w, h);
        float knob = h * (_hover ? 0.7f : 0.6f), inset = (h - knob) / 2;
        if (Checked)
        {
            Draw.Fill(g, track, h / 2f, _theme.Accent);
            Draw.Fill(g, new RectangleF(track.Right - inset - knob, track.Y + inset, knob, knob), knob / 2, _theme.OnAccent);
        }
        else
        {
            Draw.Fill(g, track, h / 2f, _theme.Card, _theme.Muted, 1.3f);
            Draw.Fill(g, new RectangleF(track.X + inset, track.Y + inset, knob, knob), knob / 2, _theme.Muted);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, _theme.Text, _theme.Card);
    }
}

/// <summary>A labelled percentage slider with a mark at 100%.</summary>
public sealed class SliderRow : Control
{
    const int Min = 50, Max = 200, Step = 10;
    readonly Theme _theme;
    int _value;
    bool _hover;

    public event Action<int>? ValueChanged;

    public SliderRow(Theme theme, string text, int value)
    {
        _theme = theme;
        _value = Math.Clamp(value, Min, Max);
        Text = AccessibleName = text;
        AccessibleRole = AccessibleRole.Slider;
        Size = new Size(StackForm.CardWidth, 58);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
    }

    public int Value
    {
        get => _value;
        set
        {
            value = Math.Clamp((int)Math.Round(value / (double)Step) * Step, Min, Max);
            if (value == _value) return;
            _value = value;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            ValueChanged?.Invoke(value);
        }
    }

    sealed class SliderAccessibleObject(SliderRow owner) : ControlAccessibleObject(owner)
    {
        public override string Value => $"{owner._value}%";
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessibleObject(this);

    int Knob => LogicalToDeviceUnits(18);
    float X(int value) => Knob / 2f + (value - Min) / (float)(Max - Min) * (Width - Knob);
    void SetFromMouse(int x) => Value = (int)(Min + (x - Knob / 2f) / (Width - Knob) * (Max - Min));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && e.Y >= Height / 2) SetFromMouse(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button == MouseButtons.Left) SetFromMouse(e.X);
        bool hover = e.Y >= Height / 2;
        if (hover == _hover) return;
        _hover = hover;
        Cursor = hover ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override bool IsInputKey(Keys key) => key is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(key);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Left or Keys.Down) Value -= Step;
        else if (e.KeyCode is Keys.Right or Keys.Up) Value += Step;
        else if (e.KeyCode == Keys.Home) Value = Min;
        else if (e.KeyCode == Keys.End) Value = Max;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Card);
        var top = new Rectangle(0, 0, Width, Height / 2);
        TextRenderer.DrawText(g, Text, Font, top, _theme.Text, Draw.Line);
        TextRenderer.DrawText(g, $"{_value}%", Font, top, _theme.Accent, Draw.Line | TextFormatFlags.Right);

        float y = Height * 0.72f, h = LogicalToDeviceUnits(4), x = X(_value), knob = Knob;
        var rail = Theme.Mix(_theme.Card, _theme.Text, 0.22f);
        Draw.Fill(g, new RectangleF(X(100) - 1, y - h * 2, 2, h * 4), 1, rail);
        Draw.Fill(g, new RectangleF(knob / 2, y - h / 2, Width - knob, h), h / 2, rail);
        Draw.Fill(g, new RectangleF(knob / 2, y - h / 2, Math.Max(h, x - knob / 2), h), h / 2, _theme.Accent);
        Draw.Fill(g, new RectangleF(x - knob / 2 + 0.5f, y - knob / 2, knob - 1, knob - 1), knob / 2, _theme.Card, Focused ? _theme.Text : _theme.Border);
        float dot = knob * (_hover ? 0.62f : 0.5f);
        Draw.Fill(g, new RectangleF(x - dot / 2, y - dot / 2 - 0.5f, dot, dot), dot / 2, _theme.Accent);
    }
}

/// <summary>A rounded button, optionally with a second line of explanation.</summary>
public sealed class FlatButton : Button
{
    readonly Theme _theme;
    readonly bool _primary;
    readonly string? _detail;
    bool _hover, _pressed;

    public FlatButton(Theme theme, string text, bool primary = false, string? detail = null)
    {
        (_theme, _primary, _detail) = (theme, primary, detail);
        Text = AccessibleName = text;
        AccessibleDescription = detail;
        Size = new Size(StackForm.CardWidth, detail is null ? 38 : 64);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var behind = Parent?.BackColor ?? _theme.Card;
        g.Clear(behind);
        var fill = _primary ? _theme.Accent : _theme.Card;
        var ink = _primary ? _theme.OnAccent : _theme.Text;
        if (_hover || _pressed) fill = Theme.Mix(fill, ink, _pressed ? 0.16f : 0.08f);
        if (!Enabled) (fill, ink) = (Theme.Mix(behind, _theme.Muted, 0.2f), _theme.Muted);
        bool focus = Focused && ShowFocusCues;
        var r = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        Draw.Fill(g, r, LogicalToDeviceUnits(6), fill, focus ? _theme.Text : _primary ? fill : _theme.Border, focus ? 2 : 1);

        if (_detail is null)
        {
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink, Draw.Line | TextFormatFlags.HorizontalCenter);
            return;
        }
        int pad = LogicalToDeviceUnits(16), half = Height / 2;
        using var bold = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(g, Text, bold, new Rectangle(pad, pad / 3, Width - 2 * pad, half - pad / 3), ink, Draw.Line);
        TextRenderer.DrawText(g, _detail, Font, new Rectangle(pad, half, Width - 2 * pad, half - pad / 3), _primary ? ink : _theme.Muted, Draw.Line);
    }
}

/// <summary>A text box inside a rounded frame that lights up when focused.</summary>
public sealed class InputBox : Panel
{
    readonly Theme _theme;
    public TextBox Box { get; }

    public InputBox(Theme theme, string name, string placeholder, bool upper = false)
    {
        _theme = theme;
        DoubleBuffered = true;
        Cursor = Cursors.IBeam;
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None, BackColor = theme.Inset, ForeColor = theme.Text, AccessibleName = name,
            PlaceholderText = placeholder, CharacterCasing = upper ? CharacterCasing.Upper : CharacterCasing.Normal,
        };
        Controls.Add(Box);
        Size = new Size(StackForm.CardWidth, 38); // after the box exists, because this lays it out
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Box.Focus();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = LogicalToDeviceUnits(12);
        Box.SetBounds(pad, (Height - Box.Height) / 2, Width - 2 * pad, Box.Height);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Card);
        Draw.Fill(e.Graphics, new RectangleF(1, 1, Width - 2.5f, Height - 2.5f), LogicalToDeviceUnits(6), _theme.Inset,
            Box.Focused ? _theme.Accent : _theme.Border, Box.Focused ? 1.8f : 1);
    }
}
