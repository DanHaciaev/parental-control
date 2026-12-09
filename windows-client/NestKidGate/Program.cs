namespace NestKidGate;

/// <summary>
/// The login gate's screen, started by NestKidService on the signed-in user's desktop:
///   --gate       full-screen "Ноутбук закрыт" over every monitor until the service says it's open
///   --warn-sec N a small "осталось N минут" banner with a countdown from N seconds
///                (--warn N, in minutes, is still understood)
///   --preview    the gate in a normal, closable window, no keyboard blocking — for looking at it
///                on a development machine without locking anything
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var mode = args.FirstOrDefault() ?? "--preview";

        if (mode is "--warn-sec" or "--warn")
        {
            // --warn-sec N: seconds left (current service); --warn N: minutes (older service).
            var value = args.Length > 1 && int.TryParse(args[1], out var v) ? v : 300;
            var seconds = mode == "--warn" ? value * 60 : value;
            // Only one banner at a time — the next stage replaces nothing, it just waits its turn.
            using var warnMutex = new Mutex(true, @"Local\NestKidWarn", out var firstWarn);
            if (!firstWarn) return;
            Application.Run(new WarnForm(seconds));
            return;
        }

        var preview = mode != "--gate";
        // One gate per session — the service may start it again while a previous one is closing.
        using var mutex = new Mutex(true, preview ? @"Local\NestKidGatePreview" : @"Local\NestKidGate", out var isNew);
        if (!isNew) return;

        using var blocker = preview ? null : new KeyboardBlocker();
        if (preview && args.Length > 1) GateForm.PreviewState = args[1];
        var main = new GateForm(Screen.PrimaryScreen ?? Screen.AllScreens[0], primary: true, preview);
        if (!preview)
        {
            foreach (var screen in Screen.AllScreens.Where(s => !s.Primary))
            {
                new GateForm(screen, primary: false, preview).Show();
            }
        }
        Application.Run(main);
    }
}
