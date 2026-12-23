using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskBridge.App;

public enum ThemeMode { System, Light, Dark }

/// <summary>Colors for the light or dark app mode chosen in Windows.</summary>
public sealed record Theme(bool Dark, Color Window, Color Card, Color Border, Color Text, Color Muted, Color Accent, Color OnAccent, Color Inset, Color Screen, Color OnScreen, Color Error)
{
    public static readonly Theme Light = new(false, Hex(0xF3F6F8), Hex(0xFFFFFF), Hex(0xD9E1E6), Hex(0x172733), Hex(0x526675),
        Hex(0x006F69), Color.White, Hex(0xEDF3F6), Hex(0x334C63), Color.White, Hex(0xB3261E));
    public static readonly Theme DarkMode = new(true, Hex(0x151C23), Hex(0x202A34), Hex(0x354450), Hex(0xF0F6FB), Hex(0xAFC0CE),
        Hex(0x51D9C2), Hex(0x062E2C), Hex(0x18212A), Hex(0x415D76), Color.White, Hex(0xFF8A80));

    static Theme? _forced;

    /// <summary>The user's choice. System follows the app mode set in Windows.</summary>
    public static ThemeMode Mode { get; set; }

    /// <summary>Read when a window opens. Set only by tests.</summary>
    public static Theme Current
    {
        get => _forced ?? Detect();
        set => _forced = value;
    }

    static Theme Detect()
    {
        if (SystemInformation.HighContrast)
        {
            return new(false, SystemColors.Window, SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
                SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Window, SystemColors.WindowText, SystemColors.Window, SystemColors.WindowText);
        }
        if (Mode != ThemeMode.System) return Mode == ThemeMode.Dark ? DarkMode : Light;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0 ? DarkMode : Light;
    }

    static Color Hex(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    public static Color Mix(Color a, Color b, float amount) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));

    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(nint hwnd, string app, string? ids);

    /// <summary>Dark scroll bars in dark mode.</summary>
    public void ApplyScrollBars(Control control)
    {
        if (Dark) control.HandleCreated += (_, _) => _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
    }

    public void ApplyTitleBar(Form form)
    {
        int dark = Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); // older Windows ignores it
    }
}

static class Draw
{
    public static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(Graphics g, RectangleF r, float radius, Color fill, Color? border = null, float width = 1)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(r, radius);
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (border is not { } color) return;
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public static void Device(Graphics g, RectangleF bounds, Color color, bool laptop)
    {
        float u = bounds.Width / 24;
        var state = g.Save();
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(u, u);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var screen = Round(new(laptop ? 4 : 2, 4, laptop ? 16 : 20, 13), 2);
        g.DrawPath(pen, screen);
        if (!laptop) g.DrawLine(pen, 12, 17, 12, 20);
        g.DrawLine(pen, laptop ? 2 : 8, 20, laptop ? 22 : 16, 20);
        g.Restore(state);
    }

    public const TextFormatFlags Line = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
}

/// <summary>Makes the tray menu match the windows.</summary>
sealed class ThemedMenuRenderer(Theme theme) : ToolStripProfessionalRenderer(new Table(theme)) 
{
    sealed class Table(Theme t) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => t.Card;
        public override Color ImageMarginGradientBegin => t.Card;
        public override Color ImageMarginGradientMiddle => t.Card;
        public override Color ImageMarginGradientEnd => t.Card;
        public override Color MenuBorder => t.Border;
        public override Color MenuItemBorder => t.Inset;
        public override Color MenuItemSelected => Theme.Mix(t.Card, t.Text, 0.08f);
        public override Color SeparatorDark => t.Border;
        public override Color SeparatorLight => t.Card;
        public override Color CheckBackground => t.Card;
        public override Color CheckSelectedBackground => t.Card;
        public override Color ButtonSelectedBorder => t.Card;
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        int pad = e.Item.Height / 8;
        Draw.Fill(e.Graphics, new(pad, 1, (e.ToolStrip?.Width ?? e.Item.Width) - 2 * pad, e.Item.Height - 2), pad + 2,
            SystemInformation.HighContrast ? theme.Accent : Theme.Mix(theme.Card, theme.Accent, theme.Dark ? .18f : .1f));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? theme.Muted : e.Item.Selected && SystemInformation.HighContrast ? theme.OnAccent : theme.Text;
        var bounds = e.TextRectangle with { Y = 0, Height = e.Item.Height };
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, e.TextColor, e.TextFormat | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
        TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, e.ImageRectangle, e.Item.Selected && SystemInformation.HighContrast ? theme.OnAccent : theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
}
