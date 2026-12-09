using System.Drawing.Drawing2D;

namespace NestKidGate;

/// <summary>
/// "Осталось N минут" in the bottom-right corner: on top, never steals focus from the game, with a
/// live countdown and a thin bar running down. Sized from its content and the screen's scale, so
/// nothing gets cut off at 125–150%. The 5-minute banner leaves by itself after 20 s; the last-minute
/// one stays until the time is up. A click dismisses it.
/// </summary>
internal sealed class WarnForm : Form
{
    private const int AutoHideSeconds = 20;

    private readonly DateTime _endsAt;
    private readonly DateTime _shownAt = DateTime.UtcNow;
    private readonly int _totalSeconds;
    private readonly bool _stayToEnd;
    private readonly Label _title = new();
    private readonly Label _countdown = new();
    private readonly ProgressLine _bar = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };

    public WarnForm(int secondsLeft)
    {
        secondsLeft = Math.Max(1, secondsLeft);
        _endsAt = DateTime.UtcNow.AddSeconds(secondsLeft);
        _totalSeconds = secondsLeft;
        _stayToEnd = secondsLeft <= 90;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Ui.Navy;
        ForeColor = Color.White;
        Font = Ui.Font(11f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(Ui.Px(this, 20), Ui.Px(this, 16), Ui.Px(this, 20), Ui.Px(this, 14));

        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 3,
            BackColor = Ui.Navy,
            Margin = new Padding(0)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var icon = new Label
        {
            Text = "", // Stopwatch
            Font = Ui.IconFont(22f),
            ForeColor = Ui.Warn,
            AutoSize = true,
            Margin = new Padding(0, Ui.Px(this, 2), Ui.Px(this, 14), 0)
        };

        _title.Font = Ui.Font(15f, FontStyle.Bold);
        _title.AutoSize = true;
        _title.Margin = new Padding(0);

        var subtitle = new Label
        {
            Text = "Сохрани игру — потом ноутбук закроется.",
            Font = Ui.Font(11f),
            ForeColor = Ui.Muted,
            AutoSize = true,
            Margin = new Padding(0, Ui.Px(this, 4), 0, 0)
        };

        _countdown.Font = Ui.Font(22f, FontStyle.Bold);
        _countdown.ForeColor = Color.White;
        _countdown.AutoSize = true;
        _countdown.TextAlign = ContentAlignment.MiddleRight;
        _countdown.Anchor = AnchorStyles.Right;
        _countdown.Margin = new Padding(Ui.Px(this, 24), 0, 0, 0);

        _bar.Height = Ui.Px(this, 4);
        _bar.Dock = DockStyle.Fill;
        _bar.Margin = new Padding(0, Ui.Px(this, 14), 0, 0);

        grid.Controls.Add(icon, 0, 0);
        grid.SetRowSpan(icon, 2);
        grid.Controls.Add(_title, 1, 0);
        grid.Controls.Add(subtitle, 1, 1);
        grid.Controls.Add(_countdown, 2, 0);
        grid.SetRowSpan(_countdown, 2);
        grid.Controls.Add(_bar, 0, 2);
        grid.SetColumnSpan(_bar, 3);
        Controls.Add(grid);

        foreach (Control c in new Control[] { this, grid, icon, _title, subtitle, _countdown, _bar })
        {
            c.Click += (_, _) => Close();
            c.Cursor = Cursors.Hand;
        }

        UpdateTexts();
        _timer.Tick += (_, _) => UpdateTexts();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Ui.RoundCorners(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PlaceInCorner();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated) PlaceInCorner();
    }

    private void PlaceInCorner()
    {
        var area = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        var margin = Ui.Px(this, 20);
        Location = new Point(area.Right - Width - margin, area.Bottom - Height - margin);
    }

    private void UpdateTexts()
    {
        var left = Math.Max(0, (int)Math.Ceiling((_endsAt - DateTime.UtcNow).TotalSeconds));
        if (left == 0 || (!_stayToEnd && (DateTime.UtcNow - _shownAt).TotalSeconds >= AutoHideSeconds))
        {
            Close();
            return;
        }
        var minutes = (left + 59) / 60;
        _title.Text = left <= 60 ? "Осталась последняя минута" : $"Осталось {Ui.Minutes(minutes)}";
        _countdown.Text = $"{left / 60}:{left % 60:00}";
        _countdown.ForeColor = left <= 60 ? Ui.Warn : Color.White;
        _bar.Fraction = Math.Min(1, left / (double)Math.Max(_totalSeconds, 300));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A thin rounded track with the remaining part filled.</summary>
internal sealed class ProgressLine : Control
{
    private double _fraction = 1;

    public double Fraction
    {
        get => _fraction;
        set { _fraction = Math.Clamp(value, 0, 1); Invalidate(); }
    }

    public ProgressLine()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Navy;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var trackPath = Ui.RoundedRect(track, Height / 2f))
        using (var trackBrush = new SolidBrush(Ui.NavyLight))
        {
            g.FillPath(trackBrush, trackPath);
        }
        var w = (float)(track.Width * _fraction);
        if (w < Height) return;
        using var fillPath = Ui.RoundedRect(new RectangleF(0, 0, w, Height - 1), Height / 2f);
        using var fillBrush = new SolidBrush(_fraction <= 0.2 ? Ui.Warn : Ui.Accent);
        g.FillPath(fillBrush, fillPath);
    }
}
