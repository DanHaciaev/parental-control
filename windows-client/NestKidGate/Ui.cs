using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NestKidGate;

/// <summary>A3 look shared by the gate and the warning banner: navy, white, light-navy muted text,
/// soft rounded shapes. Sizes go through <see cref="Px"/> so they follow the screen's scale
/// (125–150% on most laptops) instead of being fixed pixels that clip the text.</summary>
internal static class Ui
{
    public static readonly Color Navy = Color.FromArgb(0x17, 0x2E, 0x5C);
    public static readonly Color NavyDeep = Color.FromArgb(0x0E, 0x1E, 0x40);
    public static readonly Color NavyLight = Color.FromArgb(0x24, 0x3D, 0x70);
    public static readonly Color Muted = Color.FromArgb(0xAF, 0xC0, 0xDD);
    public static readonly Color Accent = Color.FromArgb(0x7F, 0xB2, 0xFF);
    public static readonly Color Danger = Color.FromArgb(0xF0, 0xA7, 0x9E);
    public static readonly Color Warn = Color.FromArgb(0xFF, 0xC8, 0x6B);

    public static string FontFamilyName { get; } =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new(FontFamilyName, size, style);

    /// <summary>Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on 10 — same code points.</summary>
    public static Font IconFont(float size) =>
        new(FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", size);

    public static int Px(Control c, int logical) => (int)Math.Round(logical * c.DeviceDpi / 96.0);

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Windows 11 rounded window corners (ignored on Windows 10).</summary>
    public static void RoundCorners(Form form)
    {
        try
        {
            var preference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(form.Handle, 33, ref preference, sizeof(int));
        }
        catch
        {
            // Older Windows — square corners.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>"1 минута", "3 минуты", "5 минут".</summary>
    public static string Minutes(int n)
    {
        var mod100 = n % 100;
        var mod10 = n % 10;
        var word = mod100 is >= 11 and <= 14 ? "минут" : mod10 == 1 ? "минута" : mod10 is >= 2 and <= 4 ? "минуты" : "минут";
        return $"{n} {word}";
    }
}

/// <summary>A pill-shaped button drawn by hand (WinForms' flat button can't round its corners).</summary>
internal sealed class PillButton : Control
{
    private bool _hover;
    private bool _pressed;

    public Color Fill { get; set; } = Color.White;
    public Color HoverFill { get; set; } = Color.FromArgb(0xE6, 0xEE, 0xFA);
    public Color TextColor { get; set; } = Ui.Navy;
    public Color Border { get; set; } = Color.Empty;
    public int HorizontalPadding { get; set; } = 28;
    public int VerticalPadding { get; set; } = 12;

    public PillButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(text.Width + Ui.Px(this, HorizontalPadding) * 2, text.Height + Ui.Px(this, VerticalPadding) * 2);
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (AutoSize) Size = GetPreferredSize(Size.Empty); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); if (AutoSize) Size = GetPreferredSize(Size.Empty); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.RoundedRect(rect, Height / 2f);
        var fill = !Enabled ? Color.FromArgb(90, Fill) : _hover || _pressed ? HoverFill : Fill;
        if (fill.A > 0)
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
        }
        if (Border != Color.Empty)
        {
            using var pen = new Pen(Border, Math.Max(1, Ui.Px(this, 1)));
            g.DrawPath(pen, path);
        }
        var textColor = Enabled ? TextColor : Color.FromArgb(160, TextColor);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}
