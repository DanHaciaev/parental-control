namespace NestKidGate;

/// <summary>"Осталось N минут" in the bottom-right corner, on top, without stealing focus from the
/// game; disappears by itself.</summary>
internal sealed class WarnForm : Form
{
    public WarnForm(int minutes)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(0x17, 0x2E, 0x5C);
        ForeColor = Color.White;
        Size = new Size(380, 112);
        var area = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        Location = new Point(area.Right - Width - 24, area.Bottom - Height - 24);

        Controls.Add(new Label
        {
            Text = minutes == 1 ? "Осталась 1 минута" : $"Осталось {minutes} мин",
            Font = new Font("Segoe UI Semibold", 16f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(20, 18)
        });
        Controls.Add(new Label
        {
            Text = "Сохрани игру — скоро ноутбук закроется.",
            Font = new Font("Segoe UI", 11f),
            ForeColor = Color.FromArgb(0xAF, 0xC0, 0xDD),
            AutoSize = true,
            Location = new Point(20, 60)
        });

        var timer = new System.Windows.Forms.Timer { Interval = 20000 };
        timer.Tick += (_, _) => Close();
        timer.Start();
    }

    protected override bool ShowWithoutActivation => true;
}
