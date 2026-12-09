using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using NestKidCommon;

namespace NestKidGate;

/// <summary>
/// "Ноутбук закрыт" — covers one monitor (the primary one carries the content). Stays on top and
/// takes focus back while the gate is up; closes only when the service reports the laptop open.
///
/// The request to mom is sent by the service as soon as the gate goes up, so the screen mostly
/// just says "мы спросили маму, ждём" — the only things to press are "Напомнить маме", the
/// offline code (folded away until needed) and signing out.
/// </summary>
internal sealed class GateForm : Form
{
    private readonly bool _primary;
    private readonly bool _preview;
    private bool _allowClose;

    private readonly Label _title = new();
    private readonly Label _status = new();
    private readonly Label _hint = new();
    private readonly PillButton _remindButton = new();
    private readonly LinkLabel _codeToggle = new();
    private readonly FlowLayoutPanel _codeRow = new();
    private readonly TextBox _codeBox = new();
    private readonly PillButton _codeButton = new();
    private readonly Label _codeError = new();
    private readonly Label _clock = new();
    private readonly StatusPulse _pulse = new();

    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _keepOnTop = new() { Interval = 400 };
    private readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 1000 };

    private DateTime _remindAvailableAt = DateTime.MinValue;

    public static string? PreviewState { get; set; }

    public GateForm(Screen screen, bool primary, bool preview)
    {
        _primary = primary;
        _preview = preview;
        Text = "Nest Kid";
        BackColor = Ui.Navy;
        ForeColor = Color.White;
        Font = Ui.Font(11f);
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;

        if (preview)
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = new Rectangle(screen.WorkingArea.X + 80, screen.WorkingArea.Y + 60, 1000, 700);
        }
        else
        {
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen.Bounds;
            TopMost = true;
            ShowInTaskbar = false;
        }

        if (primary) BuildControls();

        _poll.Tick += async (_, _) => await RefreshAsync(GateProtocol.Status);
        _poll.Start();
        if (!preview)
        {
            _keepOnTop.Tick += (_, _) => KeepOnTop();
            _keepOnTop.Start();
        }
        Shown += async (_, _) =>
        {
            Activate();
            await RefreshAsync(GateProtocol.Status);
        };
    }

    /// <summary>A soft radial glow behind the content — the A3 header feel without a header.</summary>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new LinearGradientBrush(ClientRectangle, Ui.Navy, Ui.NavyDeep, LinearGradientMode.Vertical))
        {
            g.FillRectangle(bg, ClientRectangle);
        }
        if (!_primary) return;
        var size = Math.Min(Width, Height) * 1.1f;
        var glow = new RectangleF(Width / 2f - size / 2, Height * 0.42f - size / 2, size, size);
        using var path = new GraphicsPath();
        path.AddEllipse(glow);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(70, 0x3A, 0x5F, 0xA8),
            SurroundColors = new[] { Color.FromArgb(0, Ui.Navy) }
        };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillEllipse(brush, glow);
    }

    private void BuildControls()
    {
        var column = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.None
        };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var badge = new LockBadge { Size = new Size(Ui.Px(this, 112), Ui.Px(this, 112)), Margin = new Padding(0, 0, 0, Ui.Px(this, 28)) };

        _title.Text = "Ноутбук закрыт";
        _title.Font = Ui.Font(32f, FontStyle.Bold);
        _title.AutoSize = true;
        _title.BackColor = Color.Transparent;
        _title.Margin = new Padding(0);

        var statusRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0, Ui.Px(this, 14), 0, 0),
            Anchor = AnchorStyles.None
        };
        _pulse.Size = new Size(Ui.Px(this, 14), Ui.Px(this, 14));
        _pulse.Margin = new Padding(0, Ui.Px(this, 9), Ui.Px(this, 10), 0);
        _status.AutoSize = true;
        _status.Font = Ui.Font(15f);
        _status.ForeColor = Color.White;
        _status.BackColor = Color.Transparent;
        _status.Margin = new Padding(0);
        statusRow.Controls.Add(_pulse);
        statusRow.Controls.Add(_status);

        _hint.AutoSize = true;
        _hint.MaximumSize = new Size(Ui.Px(this, 560), 0);
        _hint.Font = Ui.Font(12f);
        _hint.ForeColor = Ui.Muted;
        _hint.BackColor = Color.Transparent;
        _hint.TextAlign = ContentAlignment.MiddleCenter;
        _hint.Margin = new Padding(0, Ui.Px(this, 8), 0, Ui.Px(this, 28));
        _hint.Anchor = AnchorStyles.None;

        _remindButton.Font = Ui.Font(12f, FontStyle.Bold);
        _remindButton.AutoSize = true;
        _remindButton.Text = "Напомнить маме";
        _remindButton.Anchor = AnchorStyles.None;
        _remindButton.Margin = new Padding(0, 0, 0, Ui.Px(this, 40));
        _remindButton.Click += async (_, _) =>
        {
            _remindAvailableAt = DateTime.UtcNow.AddMinutes(2);
            await RefreshAsync(GateProtocol.Request);
        };

        // Offline code: one quiet link, the field only appears when asked for.
        _codeToggle.Text = "Нет интернета? Ввести код от мамы";
        _codeToggle.AutoSize = true;
        _codeToggle.Font = Ui.Font(11f);
        _codeToggle.LinkColor = Ui.Muted;
        _codeToggle.ActiveLinkColor = Color.White;
        _codeToggle.LinkBehavior = LinkBehavior.HoverUnderline;
        _codeToggle.BackColor = Color.Transparent;
        _codeToggle.Anchor = AnchorStyles.None;
        _codeToggle.LinkClicked += (_, _) =>
        {
            _codeToggle.Visible = false;
            _codeRow.Visible = true;
            _codeBox.Focus();
        };

        _codeRow.AutoSize = true;
        _codeRow.WrapContents = false;
        _codeRow.BackColor = Color.Transparent;
        _codeRow.Anchor = AnchorStyles.None;
        _codeRow.Visible = false;
        _codeBox.Font = Ui.Font(20f);
        _codeBox.Width = Ui.Px(this, 170);
        _codeBox.MaxLength = 6;
        _codeBox.TextAlign = HorizontalAlignment.Center;
        _codeBox.BorderStyle = BorderStyle.None;
        _codeBox.BackColor = Ui.NavyLight;
        _codeBox.ForeColor = Color.White;
        _codeBox.PlaceholderText = "• • • • • •";
        _codeBox.Margin = new Padding(0, Ui.Px(this, 8), 0, 0);
        _codeBox.KeyPress += (_, e) => { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
        _codeBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await SubmitCodeAsync();
        };
        _codeButton.Text = "Открыть";
        _codeButton.Font = Ui.Font(12f, FontStyle.Bold);
        _codeButton.AutoSize = true;
        _codeButton.Fill = Ui.NavyLight;
        _codeButton.HoverFill = Color.FromArgb(0x31, 0x4E, 0x88);
        _codeButton.TextColor = Color.White;
        _codeButton.Border = Color.FromArgb(0x4A, 0x5C, 0x82);
        _codeButton.Margin = new Padding(Ui.Px(this, 12), 0, 0, 0);
        _codeButton.Click += async (_, _) => await SubmitCodeAsync();
        _codeRow.Controls.Add(_codeBox);
        _codeRow.Controls.Add(_codeButton);

        _codeError.AutoSize = true;
        _codeError.Font = Ui.Font(11f);
        _codeError.ForeColor = Ui.Danger;
        _codeError.BackColor = Color.Transparent;
        _codeError.Anchor = AnchorStyles.None;
        _codeError.Margin = new Padding(0, Ui.Px(this, 8), 0, 0);

        foreach (Control c in new Control[] { badge, _title, statusRow, _hint, _remindButton, _codeToggle, _codeRow, _codeError })
        {
            c.Anchor = AnchorStyles.None;
            column.Controls.Add(c);
        }

        var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = Color.Transparent };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        host.Controls.Add(column, 0, 0);

        // Footer: sign out on the left, the time on the right.
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = Ui.Px(this, 72),
            ColumnCount = 2,
            BackColor = Color.Transparent,
            Padding = new Padding(Ui.Px(this, 32), 0, Ui.Px(this, 32), Ui.Px(this, 20))
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var logoff = new LinkLabel
        {
            Text = "Выйти из Windows",
            AutoSize = true,
            Font = Ui.Font(11f),
            LinkColor = Ui.Muted,
            ActiveLinkColor = Color.White,
            LinkBehavior = LinkBehavior.HoverUnderline,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom
        };
        logoff.LinkClicked += async (_, _) => await GateClient.SendAsync(GateProtocol.Logoff);
        _clock.AutoSize = true;
        _clock.Font = Ui.Font(11f);
        _clock.ForeColor = Ui.Muted;
        _clock.BackColor = Color.Transparent;
        _clock.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        footer.Controls.Add(logoff, 0, 0);
        footer.Controls.Add(_clock, 1, 0);
        UpdateClock();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();

        Controls.Add(host);
        Controls.Add(footer);

        ShowStatus(null);
    }

    private void UpdateClock() =>
        _clock.Text = DateTime.Now.ToString("HH:mm  ·  dddd, d MMMM", new System.Globalization.CultureInfo("ru-RU"));

    private async Task SubmitCodeAsync()
    {
        var code = _codeBox.Text.Trim();
        if (code.Length != 6)
        {
            _codeError.Text = "В коде 6 цифр.";
            return;
        }
        _codeBox.Text = "";
        _codeError.Text = "";
        await RefreshAsync(GateProtocol.CodePrefix + code);
    }

    private async Task RefreshAsync(string command)
    {
        var status = await GateClient.SendAsync(command);
        // --preview pending|denied: show that state without a running service (design check).
        if (status == null && _preview && PreviewState != null) status = new GateStatus { Request = PreviewState };
        if (status != null && status.Open && !_preview)
        {
            CloseAll();
            return;
        }
        if (!_primary) return;
        if (command.StartsWith(GateProtocol.CodePrefix) && status?.Message != null)
        {
            _codeError.Text = status.Message;
        }
        ShowStatus(status);
    }

    /// <summary>One headline + one hint for each state; the pulse dot shows we're waiting.</summary>
    private void ShowStatus(GateStatus? status)
    {
        if (status == null)
        {
            _status.Text = "Нет связи со службой Nest Kid";
            _hint.Text = "Ноутбук остаётся закрытым. Если это не проходит, перезагрузи ноутбук.";
            _pulse.Color = Ui.Danger;
            _pulse.Animate = false;
            _remindButton.Visible = false;
            return;
        }

        switch (status.Request)
        {
            case "pending":
                _status.Text = "Спросили маму — ждём ответа";
                _hint.Text = "Как только мама разрешит на телефоне, ноутбук откроется сам.";
                _pulse.Color = Ui.Accent;
                _pulse.Animate = true;
                _remindButton.Text = "Напомнить маме";
                _remindButton.Visible = true;
                _remindButton.Enabled = DateTime.UtcNow >= _remindAvailableAt;
                break;
            case "denied":
                _status.Text = "Мама пока не разрешила";
                _hint.Text = "Можно попросить ещё раз чуть позже.";
                _pulse.Color = Ui.Danger;
                _pulse.Animate = false;
                _remindButton.Text = "Попросить ещё раз";
                _remindButton.Visible = true;
                _remindButton.Enabled = DateTime.UtcNow >= _remindAvailableAt;
                break;
            default:
                _status.Text = "Отправляем запрос маме…";
                _hint.Text = "Как только мама разрешит на телефоне, ноутбук откроется сам.";
                _pulse.Color = Ui.Muted;
                _pulse.Animate = true;
                _remindButton.Visible = false;
                break;
        }
    }

    private void CloseAll()
    {
        foreach (var form in Application.OpenForms.OfType<GateForm>().ToList())
        {
            form._allowClose = true;
            form.Close();
        }
        Application.Exit();
    }

    private void KeepOnTop()
    {
        if (!TopMost) TopMost = true;
        if (_primary && GetForegroundWindow() != Handle)
        {
            // AttachThreadInput dance: Windows only lets the foreground thread hand focus over.
            var foreground = GetForegroundWindow();
            var fgThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
            var ourThread = GetCurrentThreadId();
            AttachThreadInput(ourThread, fgThread, true);
            BringToFront();
            SetForegroundWindow(Handle);
            AttachThreadInput(ourThread, fgThread, false);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 and the like: in gate mode only the service's "open" closes it.
        if (!_preview && !_allowClose)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
}

/// <summary>A white circle with the lock glyph and a thin outer ring.</summary>
internal sealed class LockBadge : Control
{
    public LockBadge()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ring = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var ringPen = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1, Ui.Px(this, 2))))
        {
            g.DrawEllipse(ringPen, ring);
        }
        var inset = Width * 0.12f;
        var circle = new RectangleF(inset, inset, Width - inset * 2, Height - inset * 2);
        using (var fill = new SolidBrush(Color.White))
        {
            g.FillEllipse(fill, circle);
        }
        using var icon = Ui.IconFont(Width * 0.22f);
        TextRenderer.DrawText(g, "", icon, Rectangle.Round(circle), Ui.Navy,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>A small dot that softly pulses while we're waiting for mom.</summary>
internal sealed class StatusPulse : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 50 };
    private double _phase;
    private bool _animate;

    public Color Color { get; set; } = Ui.Accent;

    public bool Animate
    {
        get => _animate;
        set
        {
            _animate = value;
            if (value) _timer.Start(); else _timer.Stop();
            Invalidate();
        }
    }

    public StatusPulse()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        _timer.Tick += (_, _) => { _phase = (_phase + 0.06) % 1.0; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var alpha = _animate ? (int)(110 + 145 * (0.5 + 0.5 * Math.Sin(_phase * Math.PI * 2))) : 255;
        using var brush = new SolidBrush(Color.FromArgb(alpha, Color));
        g.FillEllipse(brush, 1, 1, Width - 3, Height - 3);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
