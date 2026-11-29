using System.Runtime.InteropServices;
using NestKidCommon;

namespace NestKidGate;

/// <summary>
/// "Ноутбук закрыт" — covers one monitor (the primary one carries the controls). Stays on top and
/// takes focus back while the gate is up; closes only when the service reports the laptop open.
/// A3 look: navy #172E5C, white text, light-navy muted text.
/// </summary>
internal sealed class GateForm : Form
{
    private static readonly Color Navy = Color.FromArgb(0x17, 0x2E, 0x5C);
    private static readonly Color Muted = Color.FromArgb(0xAF, 0xC0, 0xDD);
    private static readonly Color DangerText = Color.FromArgb(0xF0, 0xA7, 0x9E);

    private readonly bool _primary;
    private readonly bool _preview;
    private bool _allowClose;

    private readonly Label _status = new();
    private readonly Button _requestButton = new();
    private readonly TextBox _codeBox = new();
    private readonly Button _codeButton = new();
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _keepOnTop = new() { Interval = 400 };

    public GateForm(Screen screen, bool primary, bool preview)
    {
        _primary = primary;
        _preview = preview;
        Text = "Nest Kid";
        BackColor = Navy;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 11f);
        StartPosition = FormStartPosition.Manual;

        if (preview)
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = new Rectangle(screen.WorkingArea.X + 80, screen.WorkingArea.Y + 60, 900, 640);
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

    private void BuildControls()
    {
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Navy,
            Anchor = AnchorStyles.None
        };

        var icon = new Label
        {
            Text = "", // Segoe Fluent Icons: Lock
            Font = new Font("Segoe Fluent Icons", 40f),
            AutoSize = true,
            ForeColor = Color.White,
            Margin = new Padding(0, 0, 0, 16)
        };
        var title = new Label
        {
            Text = "Ноутбук закрыт",
            Font = new Font("Segoe UI Semibold", 30f, FontStyle.Bold),
            AutoSize = true
        };
        var subtitle = new Label
        {
            Text = "Попроси маму открыть его — она решит на телефоне, на сколько.",
            Font = new Font("Segoe UI", 13f),
            ForeColor = Muted,
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Margin = new Padding(0, 6, 0, 24)
        };

        StyleButton(_requestButton, "Попросить разрешение", primary: true);
        _requestButton.Click += async (_, _) => await RefreshAsync(GateProtocol.Request);

        _status.AutoSize = true;
        _status.MaximumSize = new Size(560, 0);
        _status.Font = new Font("Segoe UI", 12f);
        _status.ForeColor = Muted;
        _status.Margin = new Padding(0, 12, 0, 28);

        var codeLabel = new Label { Text = "Нет интернета? Код от мамы:", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 0, 0, 6) };
        var codeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Navy, Margin = new Padding(0) };
        _codeBox.Font = new Font("Segoe UI", 18f);
        _codeBox.Width = 170;
        _codeBox.MaxLength = 6;
        _codeBox.TextAlign = HorizontalAlignment.Center;
        _codeBox.KeyPress += (_, e) => { if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar)) e.Handled = true; };
        _codeBox.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) await SubmitCodeAsync(); };
        StyleButton(_codeButton, "Открыть", primary: false);
        _codeButton.Margin = new Padding(12, 0, 0, 0);
        _codeButton.Click += async (_, _) => await SubmitCodeAsync();
        codeRow.Controls.Add(_codeBox);
        codeRow.Controls.Add(_codeButton);

        var logoff = new LinkLabel
        {
            Text = "Выйти из Windows",
            AutoSize = true,
            LinkColor = Muted,
            ActiveLinkColor = Color.White,
            Margin = new Padding(0, 36, 0, 0)
        };
        logoff.LinkClicked += async (_, _) => await GateClient.SendAsync(GateProtocol.Logoff);

        foreach (Control c in new Control[] { icon, title, subtitle, _requestButton, _status, codeLabel, codeRow, logoff })
        {
            panel.Controls.Add(c);
        }

        var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = Navy };
        host.Controls.Add(panel, 0, 0);
        Controls.Add(host);
    }

    private static void StyleButton(Button button, string text, bool primary)
    {
        button.Text = text;
        button.AutoSize = true;
        button.Padding = new Padding(22, 10, 22, 10);
        button.FlatStyle = FlatStyle.Flat;
        button.Font = new Font("Segoe UI Semibold", 12f, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        if (primary)
        {
            button.BackColor = Color.White;
            button.ForeColor = Navy;
            button.FlatAppearance.BorderSize = 0;
        }
        else
        {
            button.BackColor = Color.FromArgb(0x2C, 0x41, 0x6B);
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = Color.FromArgb(0x4A, 0x5C, 0x82);
        }
    }

    private async Task SubmitCodeAsync()
    {
        var code = _codeBox.Text.Trim();
        if (code.Length != 6) return;
        _codeBox.Text = "";
        await RefreshAsync(GateProtocol.CodePrefix + code);
    }

    private async Task RefreshAsync(string command)
    {
        var status = await GateClient.SendAsync(command);
        if (status == null)
        {
            if (_primary) SetStatus("Нет связи со службой Nest Kid. Ноутбук остаётся закрытым.", DangerText);
            return;
        }
        if (status.Open && !_preview)
        {
            CloseAll();
            return;
        }
        if (!_primary) return;
        _requestButton.Enabled = status.Request != "pending";
        _requestButton.Text = status.Request == "pending" ? "Запрос отправлен" : "Попросить разрешение";
        SetStatus(status.Message ?? "", status.Message != null && status.Request == "denied" || status.Message?.StartsWith("Неверный") == true
            ? DangerText : Muted);
    }

    private void SetStatus(string text, Color color)
    {
        if (!_primary) return;
        _status.Text = text;
        _status.ForeColor = color;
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
