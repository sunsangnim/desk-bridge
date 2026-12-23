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
        Padding = new Padding(20, 16, 20, 4);
        BackColor = theme.Card;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Window);
        Draw.Fill(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), LogicalToDeviceUnits(12), _theme.Card, _theme.Border);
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
        _title = new Font(font.FontFamily, 15, FontStyle.Bold);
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
        int tile = LogicalToDeviceUnits(48), left = LogicalToDeviceUnits(62), half = Height / 2;
        int top = half - tile / 2;
        var color = _connected ? _theme.Accent : _theme.Muted;
        Draw.Fill(e.Graphics, new(0, top, tile, tile), tile / 3f, Theme.Mix(_theme.Window, color, .12f));
        Draw.Device(e.Graphics, new(tile / 4f, top + tile / 4f, tile / 2f, tile / 2f), color, false);
        float dot = tile / 4f;
        Draw.Fill(e.Graphics, new(tile - dot, top + tile - dot, dot, dot), dot / 2, color, _theme.Window, dot / 5);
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
    bool _hover;

    public ToggleRow(Theme theme, string text, bool on)
    {
        _theme = theme;
        Text = AccessibleName = text;
        Checked = on;
        AutoSize = false;
        Size = new Size(StackForm.CardWidth, 34);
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
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, textWidth, Height), _theme.Text, Draw.Line);

        var track = new RectangleF(Width - w - 1.5f, (Height - h) / 2f, w, h);
        float knob = h * (Capture && _hover ? .78f : _hover ? 0.7f : 0.6f), inset = (h - knob) / 2;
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
        var rail = Theme.Mix(_theme.Card, _theme.Text, SystemInformation.HighContrast ? 1 : 0.32f);
        Draw.Fill(g, new RectangleF(X(100) - 1, y - h * 2, 2, h * 4), 1, rail);
        Draw.Fill(g, new RectangleF(knob / 2, y - h / 2, Width - knob, h), h / 2, rail);
        Draw.Fill(g, new RectangleF(knob / 2, y - h / 2, Math.Max(h, x - knob / 2), h), h / 2, _theme.Accent);
        Draw.Fill(g, new RectangleF(x - knob / 2 + 0.5f, y - knob / 2, knob - 1, knob - 1), knob / 2, _theme.Card, Focused ? _theme.Text : _theme.Border);
        float dot = knob * (Capture ? .4f : _hover ? 0.62f : 0.5f);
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

    public bool Laptop { get; set; }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = Text;
    }

    public FlatButton(Theme theme, string text, bool primary = false, string? detail = null)
    {
        (_theme, _primary, _detail) = (theme, primary, detail);
        Text = AccessibleName = text;
        AccessibleDescription = detail;
        Size = new Size(StackForm.CardWidth, detail is null ? 42 : 84);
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
        Draw.Fill(g, r, LogicalToDeviceUnits(_detail is null ? 8 : 12), fill, focus ? _theme.Text : _primary ? fill : _theme.Border, focus ? 2 : 1);

        if (_detail is null)
        {
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink, Draw.Line | TextFormatFlags.HorizontalCenter);
            return;
        }
        int unit = LogicalToDeviceUnits(4), pad = unit * 18, half = Height / 2;
        Draw.Fill(g, new(unit * 4, half - unit * 5, unit * 10, unit * 10), unit * 3, _theme.Inset);
        Draw.Device(g, new(unit * 6, half - unit * 3, unit * 6, unit * 6), _theme.Accent, Laptop);
        using var arrow = new Pen(_theme.Muted, unit * .45f);
        g.DrawLines(arrow, new Point[] { new(Width - unit * 6, half - unit), new(Width - unit * 5, half), new(Width - unit * 6, half + unit) });
        using var bold = new Font(Font.FontFamily, 11, FontStyle.Bold);
        TextRenderer.DrawText(g, Text, bold, new Rectangle(pad, unit * 3, Width - pad - unit * 9, half - unit * 3), ink, Draw.Line);
        TextRenderer.DrawText(g, _detail, Font, new Rectangle(pad, half, Width - pad - unit * 9, half - unit * 3), _primary ? ink : _theme.Muted, Draw.Line);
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
        Size = new Size(StackForm.CardWidth, 44); // after the box exists, because this lays it out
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
        Draw.Fill(e.Graphics, new RectangleF(1, 1, Width - 2.5f, Height - 2.5f), LogicalToDeviceUnits(8), _theme.Inset,
            Box.Focused ? _theme.Accent : _theme.Border, Box.Focused ? 1.8f : 1);
    }
}

/// <summary>A label with a few options side by side, of which one is chosen.</summary>
public sealed class ChoiceRow : Control
{
    readonly Theme _theme;
    readonly string[] _options;
    int _index, _hover = -1;

    public event Action<int>? IndexChanged;

    public ChoiceRow(Theme theme, string text, string[] options, int index)
    {
        (_theme, _options, _index) = (theme, options, index);
        Text = AccessibleName = text;
        AccessibleRole = AccessibleRole.ComboBox;
        Size = new Size(StackForm.CardWidth, 34);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
    }

    public int Index
    {
        get => _index;
        set
        {
            value = Math.Clamp(value, 0, _options.Length - 1);
            if (value == _index) return;
            _index = value;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            IndexChanged?.Invoke(value);
        }
    }

    sealed class ChoiceAccessibleObject(ChoiceRow owner) : ControlAccessibleObject(owner)
    {
        public override string Value => owner._options[owner._index];
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ChoiceAccessibleObject(this);

    public Rectangle OptionBounds(int index)
    {
        int width = LogicalToDeviceUnits(68), left = Width - width * _options.Length - 2;
        return new(left + width * index, 1, width, Height - 3);
    }

    int At(Point p) => Array.FindIndex(_options, o => OptionBounds(Array.IndexOf(_options, o)).Contains(p));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && At(e.Location) is >= 0 and var index) Index = index;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hover = At(e.Location);
        if (hover == _hover) return;
        _hover = hover;
        Cursor = hover >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override bool IsInputKey(Keys key) => key is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(key);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Left or Keys.Up) Index--;
        else if (e.KeyCode is Keys.Right or Keys.Down) Index++;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Card);
        var first = OptionBounds(0);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, first.Left, Height), _theme.Text, Draw.Line);
        int radius = LogicalToDeviceUnits(8);
        bool focus = Focused && ShowFocusCues;
        Draw.Fill(g, RectangleF.Union(first, OptionBounds(_options.Length - 1)), radius, _theme.Inset, focus ? _theme.Text : _theme.Border, focus ? 2 : 1);
        for (int i = 0; i < _options.Length; i++)
        {
            var r = OptionBounds(i);
            if (i == _index) Draw.Fill(g, RectangleF.Inflate(r, -3, -3), radius - 2, _theme.Accent);
            TextRenderer.DrawText(g, _options[i], Font, r, i == _index ? _theme.OnAccent : i == _hover ? _theme.Text : _theme.Muted, Draw.Line | TextFormatFlags.HorizontalCenter);
        }
    }
}
